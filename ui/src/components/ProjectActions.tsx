import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, ApiError, type ProjectDetail } from '../api/client';
import { BusyButton, ErrorNotice, errorState, type ErrorState } from './Feedback';

interface ProjectActionsProps {
  projectId: string;
  project: ProjectDetail;
  canAdmin: boolean;
  onProjectChange: (project: ProjectDetail) => void;
}

type ArchiveErrorState = ErrorState & { runIds: string[] };

export function ProjectActions({
  projectId,
  project,
  canAdmin,
  onProjectChange,
}: ProjectActionsProps) {
  const [archiveError, setArchiveError] = useState<ArchiveErrorState | null>(null);
  const [projectBusy, setProjectBusy] = useState(false);
  const [exportBusy, setExportBusy] = useState(false);
  const [exportError, setExportError] = useState<ErrorState | null>(null);
  const active = useRef(true);
  const projectIdRef = useRef(projectId);
  projectIdRef.current = projectId;

  useEffect(() => {
    active.current = true;
    return () => {
      active.current = false;
    };
  }, []);

  const isCurrent = () => active.current && projectId === projectIdRef.current;

  const changeStatus = async (archiving: boolean) => {
    if (!isCurrent()) {
      return;
    }
    setProjectBusy(true);
    setArchiveError(null);
    try {
      const nextProject = archiving
        ? await api.archiveProject(projectId)
        : await api.restoreProject(projectId);
      if (!isCurrent()) {
        return;
      }
      onProjectChange(nextProject);
    } catch (cause) {
      if (!isCurrent()) {
        return;
      }
      const runIds = cause instanceof ApiError ? cause.blockingRunIds : [];
      setArchiveError({
        ...errorState(
          cause,
          runIds.length === 0 ? () => void changeStatus(archiving) : undefined,
        ),
        runIds,
      });
    } finally {
      if (isCurrent()) {
        setProjectBusy(false);
      }
    }
  };

  const exportProject = async () => {
    if (!isCurrent()) {
      return;
    }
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
        setExportError(errorState(cause, () => void exportProject()));
      }
    } finally {
      if (isCurrent()) {
        setExportBusy(false);
      }
    }
  };

  return (
    <section className="project-policy" aria-busy={projectBusy || exportBusy}>
      {canAdmin &&
        (project.status === 'active' ? (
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
        ))}
      <BusyButton
        busy={exportBusy}
        busyLabel="Exporting…"
        disabled={project.status !== 'active'}
        onClick={() => void exportProject()}
      >
        Export project
      </BusyButton>
      <p className="muted small">
        Archive keeps every run and artifact. StoryForge does not hard delete
        projects, and an active run blocks an archive.
      </p>
      {exportError !== null && <ErrorNotice error={exportError} />}
      {archiveError && (
        <ErrorNotice error={archiveError}>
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
