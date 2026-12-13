import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, type ProjectSummary } from '../api/client';
import { StatusBadge } from '../components/StatusBadge';
import { errorMessage, when } from '../lib/format';

export function ProjectsPage() {
  const [projects, setProjects] = useState<ProjectSummary[]>([]);
  const [includeArchived, setIncludeArchived] = useState(false);
  const [name, setName] = useState('');
  const [description, setDescription] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    api
      .listProjects(includeArchived, 200)
      .then(setProjects)
      .catch((cause) => setError(errorMessage(cause)));
  }, [includeArchived]);

  const create = async () => {
    if (!name.trim()) {
      setError('A project name is required.');
      return;
    }

    setBusy(true);
    setError(null);
    try {
      await api.createProject({
        name: name.trim(),
        description: description.trim() || null,
      });
      setName('');
      setDescription('');
      setProjects(await api.listProjects(includeArchived, 200));
    } catch (cause) {
      setError(errorMessage(cause));
    } finally {
      setBusy(false);
    }
  };

  return (
    <section className="page">
      <header className="page-header">
        <div>
          <h1>Projects</h1>
          <p className="muted">Bodies of work that own their runs and artifacts.</p>
        </div>
      </header>

      {error && <p className="error" role="alert">{error}</p>}

      <form
        className="card"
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
        <button type="submit" className="primary" disabled={busy}>
          {busy ? 'Creating…' : 'Create project'}
        </button>
      </form>

      <label className="field inline">
        <input
          type="checkbox"
          checked={includeArchived}
          onChange={(event) => setIncludeArchived(event.target.checked)}
        />
        <span>Show archived projects</span>
      </label>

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
          {projects.length === 0 && (
            <tr>
              <td colSpan={4} className="muted">
                {includeArchived
                  ? 'No projects yet.'
                  : 'No active projects. Create one above.'}
              </td>
            </tr>
          )}
        </tbody>
      </table>
      {projects.length === 200 && (
        <p className="muted small">Showing the most recent 200 projects.</p>
      )}
    </section>
  );
}
