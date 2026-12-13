import { useEffect, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { api, type ProjectDetail, type WorkflowRunSummary } from '../api/client';
import { StatusBadge } from '../components/StatusBadge';
import { errorMessage, when } from '../lib/format';

export function ProjectPage() {
  const { projectId = '' } = useParams();
  const [project, setProject] = useState<ProjectDetail | null>(null);
  const [runs, setRuns] = useState<WorkflowRunSummary[]>([]);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    let active = true;
    Promise.all([api.getProject(projectId), api.listRuns(500)])
      .then(([detail, allRuns]) => {
        if (!active) {
          return;
        }
        setProject(detail);
        setRuns(allRuns.filter((run) => run.projectId === projectId));
      })
      .catch((cause) => {
        if (active) {
          setError(errorMessage(cause));
        }
      });
    return () => {
      active = false;
    };
  }, [projectId]);

  return (
    <section className="page">
      <header className="page-header">
        <div>
          <p className="muted">
            <Link to="/projects">Projects</Link>
          </p>
          <h1>{project?.name ?? 'Project'}</h1>
          {project?.description && <p>{project.description}</p>}
        </div>
        {project && <StatusBadge status={project.status} />}
      </header>

      {error && <p className="error" role="alert">{error}</p>}

      {project && (
        <p className="muted small">
          Created {when(project.createdAt)} · Updated {when(project.updatedAt)}
        </p>
      )}

      <h2>Runs</h2>
      <table className="table">
        <thead>
          <tr>
            <th>Status</th>
            <th>Workflow</th>
            <th>Run</th>
            <th>Updated</th>
          </tr>
        </thead>
        <tbody>
          {runs.map((run) => (
            <tr key={run.runId}>
              <td>
                <StatusBadge status={run.status} />
              </td>
              <td>
                {run.workflowId}@{run.workflowVersion}
              </td>
              <td>
                <Link to={`/runs/${run.runId}`}>{run.runId}</Link>
              </td>
              <td className="muted">{when(run.updatedAt)}</td>
            </tr>
          ))}
          {runs.length === 0 && (
            <tr>
              <td colSpan={4} className="muted">
                No runs in this project yet.{' '}
                <Link to={`/?project=${encodeURIComponent(projectId)}`}>
                  Start one from the workflow catalog
                </Link>
                .
              </td>
            </tr>
          )}
        </tbody>
      </table>
      {runs.length === 500 && (
        <p className="muted small">
          Showing runs from the 500 most recent runs overall. Older runs of this
          project are not listed.
        </p>
      )}
    </section>
  );
}
