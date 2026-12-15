import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, type ProjectSummary } from '../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  messageError,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { StatusBadge } from '../components/StatusBadge';
import { when } from '../lib/format';

export function ProjectsPage() {
  const [projects, setProjects] = useState<ProjectSummary[]>([]);
  const [includeArchived, setIncludeArchived] = useState(false);
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [error, setError] = useState<ErrorState | null>(null);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const formRef = useRef({ name, description });
  formRef.current = { name, description };

  const load = async (showArchived = includeArchived) => {
    setLoading(true);
    setError(null);
    try {
      setProjects(await api.listProjects(showArchived, 200));
    } catch (cause) {
      setError(errorState(cause, () => void load(showArchived)));
    } finally {
      setLoading(false);
    }
  };

  useEffect(() => {
    void load(includeArchived);
  }, [includeArchived]);

  const create = async () => {
    const values = {
      name: formRef.current.name.trim(),
      description: formRef.current.description.trim() || null,
    };
    if (!values.name) {
      setError(messageError('A project name is required.'));
      return;
    }

    setBusy(true);
    setError(null);
    try {
      await api.createProject(values);
      setName('');
      setDescription('');
    } catch (cause) {
      setError(errorState(cause, () => void create()));
      setBusy(false);
      return;
    }

    try {
      setProjects(await api.listProjects(includeArchived, 200));
    } catch (cause) {
      setError(errorState(cause, () => void load(includeArchived)));
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className="page">
      <PageHeader
        title="Projects"
        description="Bodies of work that own their runs and artifacts."
      />

      {error !== null && <ErrorNotice error={error} />}

      <form
        className="card"
        aria-busy={busy}
        onSubmit={(event) => {
          event.preventDefault();
          void create();
        }}
      >
        <h2>New project</h2>
        <label className="field">
          <span>Name</span>
          <input
            required
            maxLength={200}
            value={name}
            onChange={(event) => setName(event.target.value)}
          />
        </label>
        <label className="field">
          <span>Description</span>
          <textarea
            rows={3}
            maxLength={2000}
            value={description}
            onChange={(event) => setDescription(event.target.value)}
          />
        </label>
        <BusyButton type="submit" className="primary" busy={busy} busyLabel="Creating…">
          Create project
        </BusyButton>
      </form>

      <label className="field inline">
        <input
          type="checkbox"
          checked={includeArchived}
          onChange={(event) => setIncludeArchived(event.target.checked)}
        />
        <span>Show archived projects</span>
      </label>

      {loading && projects.length === 0 ? (
        <LoadingState label="Loading projects…" />
      ) : projects.length === 0 ? (
        error === null && (
          <EmptyState>
            {includeArchived
              ? 'No projects yet.'
              : 'No active projects. Create one above.'}
          </EmptyState>
        )
      ) : (
        <div className="table-wrap">
          <table className="table">
            <thead>
              <tr>
                <th>Status</th>
                <th>Name</th>
                <th>Runs</th>
                <th>Updated</th>
              </tr>
            </thead>
            <tbody>
              {projects.map((project) => (
                <tr key={project.projectId}>
                  <td>
                    <StatusBadge status={project.status} />
                  </td>
                  <td>
                    <Link to={`/projects/${project.projectId}`}>{project.name}</Link>
                    {project.description && (
                      <span className="muted small"> {project.description}</span>
                    )}
                  </td>
                  <td>{project.runCount}</td>
                  <td className="muted">{when(project.updatedAt)}</td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {projects.length === 200 && (
        <p className="muted small">Showing the most recent 200 projects.</p>
      )}
    </section>
  );
}
