import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, ApiError, type ProjectDetail } from '../api/client';
import { hasPermission, permissionRequiredText } from '../lib/permissions';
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
  permissions?: string[] | null;
  onProjectChange: (project: ProjectDetail, etag: string | null) => void;
  onReload: () => void;
}

type ArchiveErrorState = ErrorState & { runIds: string[] };

export function ProjectActions({
  projectId,
  project,
  etag,
  scopes,
  permissions = null,
  onProjectChange,
  onReload,
}: ProjectActionsProps) {
  const scopesLoaded = scopes !== null;
  const statusPermission =
    project.status === 'active' ? 'project.archive' : 'project.restore';
  const canChangeStatus = hasPermission(
    permissions,
    scopes,
    statusPermission,
    'admin',
  );
  const permissionNotice = permissionRequiredText(
    'Archiving and restoring',
    statusPermission,
    permissions,
  );
  const [archiveError, setArchiveError] = useState<ArchiveErrorState | null>(
    null,
  );
  const [archiveRetryLabel, setArchiveRetryLabel] = useState('Try again');
  const [projectBusy, setProjectBusy] = useState(false);
  const active = useRef(true);
  const projectBusyRef = useRef(false);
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

  return (
    <section className="project-policy" aria-busy={projectBusy}>
      {scopesLoaded &&
        (canChangeStatus ? (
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
          </>
        ) : (
          <PermissionDenied>
            {permissionNotice ?? (
              <>
                Archiving and restoring need admin access. This session has:{' '}
                {scopes?.join(', ') || 'none'}.
              </>
            )}
          </PermissionDenied>
        ))}
      <p className="muted small">
        Archive keeps every run and artifact. StoryForge does not hard delete
        projects, and an active run blocks an archive.
      </p>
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
