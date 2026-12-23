import { api, type ProjectSummary } from '../../api/client';

export async function loadOrganizationProjects(
  organizationId: string,
): Promise<ProjectSummary[]> {
  const all: ProjectSummary[] = [];
  const pageSize = 100;
  for (let offset = 0; ; offset += pageSize) {
    const page = await api.listProjects(true, pageSize, offset);
    all.push(...page);
    if (page.length < pageSize) {
      break;
    }
  }
  return all.filter(
    (project) =>
      project.organizationId === organizationId ||
      (project.organizationId == null && organizationId === 'org_local'),
  );
}
