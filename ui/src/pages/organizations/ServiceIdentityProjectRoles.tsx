import { useEffect, useRef, useState } from 'react';
import {
  api,
  type ProjectMember,
  type ProjectSummary,
} from '../../api/client';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  errorState,
  messageError,
  type ErrorState,
} from '../../components/Feedback';
import { loadOrganizationProjects } from './organizationProjects';
import { RoleSelector } from './RoleSelector';

export function ServiceIdentityProjectRoles({
  organizationId,
  identityId,
  busy,
  mutate,
  onError,
}: {
  organizationId: string;
  identityId: string;
  busy: string | null;
  mutate: (
    key: string,
    action: () => Promise<void>,
    successMessage?: string,
  ) => Promise<boolean>;
  onError: (error: ErrorState) => void;
}) {
  const [projects, setProjects] = useState<ProjectSummary[]>([]);
  const [projectsLoading, setProjectsLoading] = useState(true);
  const [projectsError, setProjectsError] = useState<string | null>(null);
  const [projectId, setProjectId] = useState('');
  const [projectMembers, setProjectMembers] = useState<ProjectMember[] | null>(
    null,
  );
  const [projectMembersLoading, setProjectMembersLoading] = useState(false);
  const [projectMembersError, setProjectMembersError] = useState<string | null>(
    null,
  );
  const [projectRoles, setProjectRoles] = useState<string[]>([]);
  const [projectRefresh, setProjectRefresh] = useState(0);
  const alive = useRef(true);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    let active = true;
    setProjectsLoading(true);
    setProjectsError(null);
    loadOrganizationProjects(organizationId)
      .then((organizationProjects) => {
        if (!active || !alive.current) {
          return;
        }
        setProjects(organizationProjects);
        setProjectId((current) =>
          current &&
          organizationProjects.some((project) => project.projectId === current)
            ? current
            : (organizationProjects[0]?.projectId ?? ''),
        );
      })
      .catch((cause) => {
        if (active && alive.current) {
          setProjectsError(errorState(cause).message);
        }
      })
      .finally(() => {
        if (active && alive.current) {
          setProjectsLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [organizationId]);

  useEffect(() => {
    if (!projectId) {
      setProjectMembers(null);
      setProjectRoles([]);
      setProjectMembersError(null);
      setProjectMembersLoading(false);
      return undefined;
    }
    let active = true;
    setProjectMembersLoading(true);
    setProjectMembersError(null);
    api
      .projectMembers(projectId)
      .then((result) => {
        if (!active || !alive.current) {
          return;
        }
        setProjectMembers(result.members);
        const member = result.members.find(
          (item) =>
            item.principalType === 'service' &&
            item.principalId === identityId,
        );
        setProjectRoles(member ? [...member.roles] : []);
      })
      .catch((cause) => {
        if (active && alive.current) {
          setProjectMembers(null);
          setProjectRoles([]);
          setProjectMembersError(errorState(cause).message);
        }
      })
      .finally(() => {
        if (active && alive.current) {
          setProjectMembersLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [identityId, projectId, projectRefresh]);

  const currentProjectMember =
    projectMembers?.find(
      (item) =>
        item.principalType === 'service' && item.principalId === identityId,
    ) ?? null;
  const hasExistingProjectRoles = (currentProjectMember?.roles.length ?? 0) > 0;

  const saveProjectRoles = () => {
    if (!projectId || busy !== null) {
      return;
    }
    if (projectRoles.length === 0) {
      onError(
        messageError('Select at least one project role, or remove the project roles.'),
      );
      return;
    }
    void mutate(
      `project-roles:${projectId}`,
      async () => {
        await api.setProjectServiceIdentityRoles(
          projectId,
          identityId,
          projectRoles,
        );
        if (alive.current) {
          setProjectRefresh((value) => value + 1);
        }
      },
      'Project roles saved.',
    );
  };

  const removeProjectRoles = () => {
    if (!projectId || busy !== null) {
      return;
    }
    void mutate(
      `remove-project-roles:${projectId}`,
      async () => {
        await api.removeProjectServiceIdentityRoles(projectId, identityId);
        if (alive.current) {
          setProjectRefresh((value) => value + 1);
        }
      },
      'Project roles removed.',
    );
  };

  return (
    <div>
      <h3>Project roles</h3>
      {projectsLoading ? (
        <LoadingState label="Loading projects…" />
      ) : projectsError !== null ? (
        <ErrorNotice message={projectsError} />
      ) : projects.length === 0 ? (
        <p className="muted">
          No projects are available for this organization.
        </p>
      ) : (
        <>
          <label className="field">
            <span>Project</span>
            <select
              value={projectId}
              onChange={(event) => setProjectId(event.target.value)}
            >
              {projects.map((project) => (
                <option key={project.projectId} value={project.projectId}>
                  {project.name}
                </option>
              ))}
            </select>
          </label>
          {projectMembersLoading ? (
            <LoadingState label="Loading project roles…" />
          ) : projectMembersError !== null ? (
            <ErrorNotice message={projectMembersError} />
          ) : (
            <>
              <RoleSelector
                legend="Project roles"
                roles={projectRoles}
                onChange={setProjectRoles}
              />
              <div className="actions">
                <BusyButton
                  busy={busy === `project-roles:${projectId}`}
                  busyLabel="Saving…"
                  onClick={saveProjectRoles}
                >
                  Save project roles
                </BusyButton>
                <BusyButton
                  className="danger"
                  disabled={!hasExistingProjectRoles}
                  busy={busy === `remove-project-roles:${projectId}`}
                  busyLabel="Removing…"
                  onClick={removeProjectRoles}
                >
                  Remove project roles
                </BusyButton>
              </div>
            </>
          )}
        </>
      )}
    </div>
  );
}
