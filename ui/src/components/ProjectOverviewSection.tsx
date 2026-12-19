import type { ProjectDetail } from '../api/client';
import { when } from '../lib/format';
import { ProjectActions } from './ProjectActions';
import { ProjectEditForm } from './ProjectEditForm';

interface ProjectOverviewSectionProps {
  projectId: string;
  project: ProjectDetail;
  etag: string | null;
  scopes: string[] | null;
  permissions: string[] | null;
  onProjectChange: (project: ProjectDetail, etag: string | null) => void;
  onReload: () => void;
}

export function ProjectOverviewSection({
  projectId,
  project,
  etag,
  scopes,
  permissions,
  onProjectChange,
  onReload,
}: ProjectOverviewSectionProps) {
  return (
    <section className="card project-section" aria-labelledby="project-overview">
      <h2 id="project-overview" tabIndex={-1}>
        Overview
      </h2>
      <p className="muted small">
        Created {when(project.createdAt)} · Updated {when(project.updatedAt)}
      </p>
      <ProjectEditForm
        projectId={projectId}
        project={project}
        etag={etag}
        scopes={scopes}
        permissions={permissions}
        onProjectChange={onProjectChange}
        onReload={onReload}
      />
      <ProjectActions
        projectId={projectId}
        project={project}
        etag={etag}
        scopes={scopes}
        permissions={permissions}
        onProjectChange={onProjectChange}
        onReload={onReload}
      />
    </section>
  );
}
