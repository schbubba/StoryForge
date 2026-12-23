import { useEffect, useState } from 'react';
import {
  api,
  type Organization,
  type OrganizationInvitation,
  type OrganizationMember,
} from '../../api/client';
import { serviceIdentitiesApi } from '../../api/serviceIdentitiesApi';
import { loadOrganizationProjects } from './organizationProjects';

type CheckState = 'checking' | 'ready' | 'unavailable';

const onboardingKey = (organizationId: string) =>
  `storyforge.organization-onboarding.${organizationId}`;

function isDismissed(organizationId: string): boolean {
  try {
    return window.localStorage.getItem(onboardingKey(organizationId)) === 'dismissed';
  } catch {
    return false;
  }
}

function setDismissed(organizationId: string, dismissed: boolean) {
  try {
    const key = onboardingKey(organizationId);
    if (dismissed) {
      window.localStorage.setItem(key, 'dismissed');
    } else {
      window.localStorage.removeItem(key);
    }
  } catch {
    // Storage can be unavailable in private or restricted browser sessions.
  }
}

type Step = {
  id: string;
  title: string;
  description: string;
  state: 'done' | 'todo' | 'checking' | 'unavailable';
  link?: { label: string; to: string };
  anchor?: { label: string; href: string };
};

const stateLabel = (state: Step['state']) => {
  if (state === 'done') {
    return 'Done';
  }
  if (state === 'checking') {
    return 'Checking';
  }
  if (state === 'unavailable') {
    return 'Unavailable';
  }
  return 'To do';
};

export function OnboardingChecklistCard({
  organization,
  members,
  invitations,
  canReadMembers,
  canReadServiceIdentities,
  canReadProjects,
  canUpdateProfile,
  canManageMembers,
  refreshSignal = 0,
}: {
  organization: Organization;
  members: OrganizationMember[];
  invitations: OrganizationInvitation[];
  canReadMembers: boolean;
  canReadServiceIdentities: boolean;
  canReadProjects: boolean;
  canUpdateProfile: boolean;
  canManageMembers: boolean;
  refreshSignal?: number;
}) {
  const [dismissed, setDismissedState] = useState(() =>
    isDismissed(organization.organizationId),
  );
  const [refreshToken, setRefreshToken] = useState(0);
  const [serviceIdentities, setServiceIdentities] = useState<{
    state: CheckState;
    count: number;
  }>({ state: 'checking', count: 0 });
  const [runs, setRuns] = useState<{
    state: CheckState;
    hasRun: boolean;
    hasProjects: boolean;
  }>({ state: 'checking', hasRun: false, hasProjects: false });
  const [readiness, setReadiness] = useState<{
    state: CheckState;
    ready: boolean;
  }>({ state: 'checking', ready: false });

  useEffect(() => {
    let active = true;

    if (!canReadServiceIdentities) {
      setServiceIdentities({ state: 'unavailable', count: 0 });
    } else {
      setServiceIdentities({ state: 'checking', count: 0 });
      serviceIdentitiesApi
        .serviceIdentities(organization.organizationId)
        .then((list) => {
          if (!active) {
            return;
          }
          setServiceIdentities({
            state: 'ready',
            count: list.filter((item) => item.status !== 'revoked').length,
          });
        })
        .catch(() => {
          if (active) {
            setServiceIdentities({ state: 'unavailable', count: 0 });
          }
        });
    }

    if (!canReadProjects) {
      setRuns({
        state: 'unavailable',
        hasRun: false,
        hasProjects: false,
      });
    } else {
      setRuns({ state: 'checking', hasRun: false, hasProjects: false });
      loadOrganizationProjects(organization.organizationId)
        .then(async (projects) => {
          if (!active) {
            return;
          }
          const projectIds = new Set(
            projects.map((project) => project.projectId),
          );
          if (projectIds.size === 0) {
            setRuns({ state: 'ready', hasRun: false, hasProjects: false });
            return;
          }
          const allRuns = [];
          const pageSize = 200;
          for (let offset = 0; ; offset += pageSize) {
            const page = await api.listRuns({ limit: pageSize, offset });
            allRuns.push(...page);
            if (page.length < pageSize) {
              break;
            }
          }
          if (!active) {
            return;
          }
          setRuns({
            state: 'ready',
            hasRun: allRuns.some(
              (run) => run.projectId != null && projectIds.has(run.projectId),
            ),
            hasProjects: true,
          });
        })
        .catch(() => {
          if (active) {
            setRuns({
              state: 'unavailable',
              hasRun: false,
              hasProjects: false,
            });
          }
        });
    }

    setReadiness({ state: 'checking', ready: false });
    api
      .readinessSummary()
      .then((summary) => {
        if (active) {
          setReadiness({
            state: 'ready',
            ready: summary.status === 'ready',
          });
        }
      })
      .catch(() => {
        if (active) {
          setReadiness({ state: 'unavailable', ready: false });
        }
      });

    return () => {
      active = false;
    };
  }, [
    organization.organizationId,
    refreshToken,
    refreshSignal,
    canReadServiceIdentities,
    canReadProjects,
  ]);

  if (dismissed) {
    return (
      <section className="card" aria-labelledby="onboarding-heading">
        <h2 id="onboarding-heading" tabIndex={-1}>
          Organization setup
        </h2>
        <p className="muted">The setup checklist is hidden for this organization.</p>
        <div className="actions">
          <button
            type="button"
            onClick={() => {
              setDismissed(organization.organizationId, false);
              setDismissedState(false);
            }}
          >
            Show onboarding checklist
          </button>
        </div>
      </section>
    );
  }

  const profileComplete = Boolean(organization.description?.trim());
  const hasMemberOrInvitation =
    members.some((member) => !member.isOwner) ||
    invitations.some((invitation) => invitation.status === 'pending');
  const hasMemberRole = members.some(
    (member) => !member.isOwner && (member.roles?.length ?? 0) > 0,
  );
  const hasServiceIdentity =
    serviceIdentities.state === 'ready' && serviceIdentities.count > 0;

  const steps: Step[] = [
    {
      id: 'profile',
      title: 'Complete the organization profile',
      description: profileComplete
        ? 'The profile description is set.'
        : canUpdateProfile
          ? 'Add a short description so members know what this organization is for.'
          : 'Ask a member with organization.update to add a profile description.',
      state: profileComplete ? 'done' : 'todo',
      anchor: { label: 'Open organization profile', href: '#profile-heading' },
    },
    {
      id: 'members',
      title: 'Invite or add a member',
      description: !canReadMembers
        ? 'Your session cannot read members or invitations. Ask an administrator for organization.members.read.'
        : hasMemberOrInvitation
          ? 'Another member or a pending invitation is ready.'
          : canManageMembers
            ? 'Invite a teammate or create a local user for the organization.'
            : 'Ask a member with organization.members.manage to invite a teammate.',
      state: !canReadMembers
        ? 'unavailable'
        : hasMemberOrInvitation
          ? 'done'
          : 'todo',
      anchor: { label: 'Open members and invitations', href: '#members-heading' },
    },
    {
      id: 'access',
      title: 'Set roles or create a service identity',
      description:
        hasMemberRole || hasServiceIdentity
          ? 'Organization roles or a service identity are configured.'
          : !canReadMembers && !canReadServiceIdentities
            ? 'Your session cannot check member roles or service identities. Ask an administrator for read access.'
            : serviceIdentities.state === 'checking'
              ? 'Checking service identities and member roles.'
              : serviceIdentities.state === 'unavailable'
                ? 'Service identities could not be checked. Open the service identities section or retry.'
                : 'Assign roles to a member or create a service identity for automation.',
      state:
        hasMemberRole || hasServiceIdentity
          ? 'done'
          : !canReadMembers && !canReadServiceIdentities
            ? 'unavailable'
            : serviceIdentities.state === 'checking'
              ? 'checking'
              : serviceIdentities.state === 'unavailable'
                ? 'unavailable'
                : 'todo',
      anchor: {
        label: 'Open service identities',
        href: '#service-identities-heading',
      },
    },
    {
      id: 'readiness',
      title: 'Check runtime and provider readiness',
      description:
        readiness.state === 'checking'
          ? 'Checking host readiness.'
          : readiness.state === 'unavailable'
            ? 'The readiness check did not answer. Open Settings to check the host and runtime.'
            : readiness.ready
              ? 'The host reports ready.'
              : 'The host reports degraded readiness. Open Settings to review runtime and providers.',
      state:
        readiness.state === 'checking'
          ? 'checking'
          : readiness.state === 'unavailable'
            ? 'unavailable'
            : readiness.ready
              ? 'done'
              : 'todo',
      link: { label: 'Open Settings', to: '/settings' },
    },
    {
      id: 'run',
      title: 'Start a workflow run',
      description: !canReadProjects
        ? 'Your session cannot read projects or runs. Open Workflows if you can start a run.'
        : runs.state === 'checking'
          ? 'Checking projects and workflow runs.'
          : runs.state === 'unavailable'
            ? 'Workflow runs could not be checked. Open Runs to inspect runs or try again.'
            : runs.hasRun
              ? 'This organization has started a workflow run.'
              : !organization.isActive
                ? 'Make this organization active, then start a workflow from Workflows.'
                : runs.hasProjects
                  ? 'Open Workflows, choose a package and start a run for a project.'
                  : 'Create a project, then start a workflow from Workflows.',
      state: !canReadProjects
        ? 'unavailable'
        : runs.state === 'checking'
          ? 'checking'
          : runs.state === 'unavailable'
            ? 'unavailable'
            : runs.hasRun
              ? 'done'
              : 'todo',
      link: {
        label: runs.hasRun ? 'Open Runs' : 'Open Workflows',
        to: runs.hasRun ? '/runs' : '/',
      },
    },
  ];

  return (
    <section className="card" aria-labelledby="onboarding-heading">
      <h2 id="onboarding-heading" tabIndex={-1}>
        Organization setup
      </h2>
      <p className="muted">
        Use this checklist to get the organization ready. You can hide it and
        return later.
      </p>
      <ul className="list">
        {steps.map((step) => (
          <li key={step.id} className="list-item">
            <div>
              <strong>{step.title}</strong>
              <p className="muted">{step.description}</p>
              {step.link && <a href={step.link.to}>{step.link.label}</a>}
              {step.anchor && <a href={step.anchor.href}>{step.anchor.label}</a>}
            </div>
            <span className="badge">{stateLabel(step.state)}</span>
          </li>
        ))}
      </ul>
      <div className="actions">
        <button
          type="button"
          onClick={() => setRefreshToken((value) => value + 1)}
        >
          Refresh checklist
        </button>
        <button
          type="button"
          onClick={() => {
            setDismissed(organization.organizationId, true);
            setDismissedState(true);
          }}
        >
          Dismiss checklist
        </button>
      </div>
    </section>
  );
}
