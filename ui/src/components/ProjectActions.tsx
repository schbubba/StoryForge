import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, ApiError, type ProjectDetail, type QaBlocker } from '../api/client';
import { hasScope } from '../api/session';
import { artifactBrowserUrl } from '../lib/artifacts';
import {
  BusyButton,
  ErrorNotice,
  PermissionDenied,
  errorState,
  type ErrorState,
} from './Feedback';

interface ProjectActionsProps {
  projectId: string;
  project: ProjectDetail;
  etag: string | null;
  scopes: string[] | null;
  onProjectChange: (project: ProjectDetail, etag: string | null) => void;
  onReload: () => void;
}

type ArchiveErrorState = ErrorState & { runIds: string[] };
type ExportErrorState = ErrorState & { blockers: QaBlocker[] };

export function ProjectActions({
  projectId,
  project,
  etag,
  scopes,
  onProjectChange,
  onReload,
}: ProjectActionsProps) {
  const scopesLoaded = scopes !== null;
  const canAdmin = scopes?.includes('admin') ?? false;
  const canRun = hasScope(scopes, 'run');
  const [archiveError, setArchiveError] = useState<ArchiveErrorState | null>(null);
  const [archiveRetryLabel, setArchiveRetryLabel] = useState('Try again');
  const [projectBusy, setProjectBusy] = useState(false);
  const [exportBusy, setExportBusy] = useState(false);
  const [exportError, setExportError] = useState<ExportErrorState | null>(null);
  const active = useRef(true);
  const projectBusyRef = useRef(false);
  const exportBusyRef = useRef(false);
  const lastEtag = useRef(etag);
  const projectIdRef = useRef(projectId);
  projectIdRef.current = projectId;

  useEffect(() => {
    active.current = true;
    return () => {
      active.current = false;
    };
  }, []);

  useEffect(() => {
    if (lastEtag.current === etag) {
      return;
    }
    lastEtag.current = etag;
    setArchiveError(null);
    setExportError(null);
  }, [etag]);

  const isCurrent = () => active.current && projectId === projectIdRef.current;

  const reloadProject = () => {
    setArchiveError(null);
    setArchiveRetryLabel('Try again');
    onReload();
  };

  const changeStatus = async (archiving: boolean) => {
    if (!isCurrent() || projectBusyRef.current) {
      return;
    }
    projectBusyRef.current = true;
    setProjectBusy(true);
    setArchiveError(null);
    try {
      const result = archiving
        ? await api.archiveProject(projectId, etag)
        : await api.restoreProject(projectId, etag);
      if (!isCurrent()) {
        return;
      }
      onProjectChange(result.project, result.etag);
    } catch (cause) {
      if (!isCurrent()) {
        return;
      }
      if (cause instanceof ApiError && cause.status === 412) {
        setArchiveRetryLabel('Reload project');
        setArchiveError({
          message:
            'This project changed since you opened it. Reload the project before you archive or restore.',
          requestId: cause.requestId,
          retry: () => reloadProject(),
          runIds: [],
        });
        return;
      }
      const runIds = cause instanceof ApiError ? cause.blockingRunIds : [];
      setArchiveRetryLabel(runIds.length > 0 ? 'Reload project' : 'Try again');
      setArchiveError({
        ...errorState(
          cause,
          runIds.length > 0
            ? () => reloadProject()
            : () => void changeStatus(archiving),
        ),
        runIds,
      });
    } finally {
      projectBusyRef.current = false;
      if (isCurrent()) {
        setProjectBusy(false);
      }
    }
  };

  const exportProject = async () => {
    if (!isCurrent() || exportBusyRef.current) {
      return;
    }
    exportBusyRef.current = true;
    setExportBusy(true);
    setExportError(null);
    try {
      const file = await api.createExport(projectId);
      if (!isCurrent()) {
        return;
      }
      const link = document.createElement('a');
      link.href = file.downloadUrl;
      link.download = file.fileName;
      link.click();
    } catch (cause) {
      if (isCurrent()) {
        setExportError({
          ...errorState(cause, () => void exportProject()),
          blockers: cause instanceof ApiError ? cause.blockers : [],
        });
      }
    } finally {
      exportBusyRef.current = false;
      if (isCurrent()) {
        setExportBusy(false);
      }
    }
  };

  return (
    <section className="project-policy" aria-busy={projectBusy || exportBusy}>
      {scopesLoaded &&
        (canAdmin ? (
          <>
            {project.status === 'active' ? (
              <BusyButton
                busy={projectBusy}
                busyLabel="Archiving…"
                onClick={() => void changeStatus(true)}
              >
                Archive project
              </BusyButton>
            ) : (
              <BusyButton
                busy={projectBusy}
                busyLabel="Restoring…"
                onClick={() => void changeStatus(false)}
              >
                Restore project
              </BusyButton>
            )}
            <BusyButton
              busy={exportBusy}
              busyLabel="Exporting…"
              disabled={project.status !== 'active'}
              onClick={() => void exportProject()}
            >
              Export project
            </BusyButton>
          </>
        ) : canRun ? (
          <>
            <BusyButton
              busy={exportBusy}
              busyLabel="Exporting…"
              disabled={project.status !== 'active'}
              onClick={() => void exportProject()}
            >
              Export project
            </BusyButton>
            <PermissionDenied>
              Archiving and restoring need admin access.
            </PermissionDenied>
          </>
        ) : (
          <PermissionDenied>
            Exporting, archiving and restoring need additional scopes. This
            session has: {scopes?.join(', ') || 'none'}.
          </PermissionDenied>
        ))}
      <p className="muted small">
        Archive keeps every run and artifact. StoryForge does not hard delete
        projects, and an active run blocks an archive.
      </p>
      {exportError !== null && (
        <ErrorNotice
          title={
            exportError.blockers.length > 0
              ? 'Export blocked by the QA gate'
              : undefined
          }
          error={exportError}
        >
          {exportError.blockers.length > 0 && (
            <div className="export-blockers">
              <p>The open QA gate has these blockers:</p>
              <ul>
                {exportError.blockers.map((blocker, index) => (
                  <li
                    key={`${blocker.code}:${blocker.artifactId}@${blocker.version}:${index}`}
                  >
                    {blocker.message}{' '}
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
            </div>
          )}
        </ErrorNotice>
      )}
      {archiveError && (
        <ErrorNotice error={archiveError} retryLabel={archiveRetryLabel}>
          {archiveError.runIds.length > 0 && (
            <p>
              {archiveError.runIds.map((runId) => (
                <Link key={runId} to={`/runs/${runId}`}>
                  {runId}{' '}
                </Link>
              ))}
            </p>
          )}
        </ErrorNotice>
      )}
    </section>
  );
}
