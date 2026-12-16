import type { ProjectSummary } from '../api/client';

interface ArtifactFiltersProps {
  projectId: string;
  projects: ProjectSummary[];
  query: string;
  onProjectChange: (projectId: string) => void;
  onQueryChange: (query: string) => void;
}

export function ArtifactFilters({
  projectId,
  projects,
  query,
  onProjectChange,
  onQueryChange,
}: ArtifactFiltersProps) {
  const projectInList = projects.some(
    (project) => project.projectId === projectId,
  );
  return (
    <div className="card artifact-filters" aria-label="Artifact filters">
      <label className="field">
        <span>Project</span>
        <select
          value={projectId}
          onChange={(event) => onProjectChange(event.target.value)}
        >
          <option value="">Select a project</option>
          {projectId && !projectInList && (
            <option value={projectId}>{projectId}</option>
          )}
          {projects.map((project) => (
            <option key={project.projectId} value={project.projectId}>
              {project.name}
              {project.status === 'archived' ? ' (archived)' : ''}
            </option>
          ))}
        </select>
      </label>
      <label className="field">
        <span>Search artifacts</span>
        <input
          type="search"
          value={query}
          placeholder="Name, artifact id, type, media type, run or step"
          onChange={(event) => onQueryChange(event.target.value)}
        />
      </label>
    </div>
  );
}
