import { useEffect, useRef, useState } from 'react';
import { api, type Organization, type OrganizationInvitation, type OrganizationMember } from '../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { permissionRequiredText } from '../lib/permissions';
import { useOrganization } from '../lib/organizationContext';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';

const ASSIGNABLE_ROLES = ['administrator', 'manager', 'contributor', 'viewer'];

function RoleSelector({
  legend,
  roles,
  onChange,
}: {
  legend: string;
  roles: string[];
  onChange: (roles: string[]) => void;
}) {
  return (
    <fieldset className="field">
      <legend>{legend}</legend>
      <div className="role-options">
        {ASSIGNABLE_ROLES.map((role) => (
          <label key={role}>
            <input
              type="checkbox"
              checked={roles.includes(role)}
              onChange={() =>
                onChange(
                  roles.includes(role)
                    ? roles.filter((item) => item !== role)
                    : [...roles, role],
                )
              }
            />
            <span>{role}</span>
          </label>
        ))}
      </div>
    </fieldset>
  );
}

export function OrganizationsPage() {
  return (
    <SessionPermissionsBoundary>
      <OrganizationsPageContent />
    </SessionPermissionsBoundary>
  );
}

function OrganizationsPageContent() {
  const { permissions, can } = useSessionPermissions();
  const organizationContext = useOrganization();
  const alive = useRef(true);
  const selectedIdRef = useRef<string | null>(null);
  const lastActiveOrganizationId = useRef(
    organizationContext.activeOrganizationId,
  );
  const refreshGeneration = useRef(0);

  const [organizations, setOrganizations] = useState<Organization[]>([]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [members, setMembers] = useState<OrganizationMember[]>([]);
  const [memberRoleDrafts, setMemberRoleDrafts] = useState<
    Record<string, string[]>
  >({});
  const [orgInvitations, setOrgInvitations] = useState<
    OrganizationInvitation[]
  >([]);
  const [myInvitations, setMyInvitations] = useState<OrganizationInvitation[]>(
    [],
  );
  const [loading, setLoading] = useState(true);
  const [error, setError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);

  const [createName, setCreateName] = useState('');
  const [createDescription, setCreateDescription] = useState('');
  const [profileName, setProfileName] = useState('');
  const [profileDescription, setProfileDescription] = useState('');
  const [inviteLoginName, setInviteLoginName] = useState('');
  const [inviteRoles, setInviteRoles] = useState<string[]>(['viewer']);
  const [userDisplayName, setUserDisplayName] = useState('');
  const [userLoginName, setUserLoginName] = useState('');
  const [userPassword, setUserPassword] = useState('');
  const [userRole, setUserRole] = useState('viewer');
  const [transferUserId, setTransferUserId] = useState('');
  const [previousOwnerRole, setPreviousOwnerRole] = useState('administrator');

  const selected =
    organizations.find(
      (organization) => organization.organizationId === selectedId,
    ) ?? null;

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  const applyMembers = (
    nextMembers: OrganizationMember[],
    resetTransfer: boolean,
  ) => {
    setMembers(nextMembers);
    setMemberRoleDrafts(
      Object.fromEntries(
        nextMembers.map((member) => [
          member.userId,
          member.roles.filter((role) => role !== 'owner'),
        ]),
      ),
    );
    const firstNonOwner =
      nextMembers.find((member) => !member.isOwner)?.userId ?? '';
    if (resetTransfer) {
      setTransferUserId(firstNonOwner);
    } else {
      setTransferUserId((current) => current || firstNonOwner);
    }
  };

  const selectOrganization = (organizationId: string | null) => {
    selectedIdRef.current = organizationId;
    setSelectedId(organizationId);
  };

  const resolveSelectedId = (
    list: Organization[],
    preferredId?: string,
  ): string | null => {
    const wanted = preferredId ?? selectedIdRef.current;
    if (wanted && list.some((item) => item.organizationId === wanted)) {
      return wanted;
    }
    return (
      list.find((item) => item.isActive)?.organizationId ??
      list[0]?.organizationId ??
      null
    );
  };

  const loadMembers = async (organizationId: string) => {
    const generation = refreshGeneration.current;
    const result = await api.organizationMembers(organizationId);
    if (
      !alive.current ||
      selectedIdRef.current !== organizationId ||
      generation !== refreshGeneration.current
    ) {
      return;
    }
    applyMembers(result.members, false);
  };

  const loadOrgInvitations = async (organizationId: string) => {
    const generation = refreshGeneration.current;
    const list = await api.organizationInvitations(organizationId);
    if (
      alive.current &&
      selectedIdRef.current === organizationId &&
      generation === refreshGeneration.current
    ) {
      setOrgInvitations(list);
    }
  };

  useEffect(() => {
    let active = true;
    const generation = ++refreshGeneration.current;
    setLoading(true);
    setError(null);
    Promise.all([api.organizations(), api.myInvitations()])
      .then(([list, invitations]) => {
        if (!active || generation !== refreshGeneration.current) {
          return;
        }
        setOrganizations(list);
        setMyInvitations(invitations);
        selectOrganization(resolveSelectedId(list));
      })
      .catch((cause) => {
        if (active && generation === refreshGeneration.current) {
          setError(errorState(cause));
        }
      })
      .finally(() => {
        if (active) {
          setLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, []);

  useEffect(() => {
    if (selectedId === null) {
      setMembers([]);
      setMemberRoleDrafts({});
      setOrgInvitations([]);
      return;
    }
    let active = true;
    const generation = refreshGeneration.current;
    const requestedSelectedId = selectedId;
    Promise.all([
      api.organizationMembers(requestedSelectedId),
      api.organizationInvitations(requestedSelectedId),
    ])
      .then(([memberResult, invitations]) => {
        if (
          !active ||
          !alive.current ||
          selectedIdRef.current !== requestedSelectedId ||
          generation !== refreshGeneration.current
        ) {
          return;
        }
        applyMembers(memberResult.members, true);
        setOrgInvitations(invitations);
      })
      .catch((cause) => {
        if (
          active &&
          alive.current &&
          selectedIdRef.current === requestedSelectedId &&
          generation === refreshGeneration.current
        ) {
          setError(errorState(cause));
        }
      });
    return () => {
      active = false;
    };
  }, [selectedId]);

  useEffect(() => {
    if (selected) {
      setProfileName(selected.name);
      setProfileDescription(selected.description ?? '');
    }
  }, [selected?.organizationId, selected?.name, selected?.description]);

  const refreshContext = async () => {
    try {
      await organizationContext.refresh();
    } catch {
      // The organization data still refreshes when identity refresh fails.
    }
  };

  const refreshOrgData = async (
    preferredId?: string,
    refreshIdentity = true,
  ) => {
    const generation = ++refreshGeneration.current;
    const [list, myInvitationList] = await Promise.all([
      api.organizations(),
      api.myInvitations(),
    ]);
    if (!alive.current || generation !== refreshGeneration.current) {
      return;
    }
    const organizationId = resolveSelectedId(list, preferredId);
    const activeIdFromList =
      list.find((item) => item.isActive)?.organizationId ?? null;
    const selectedChanged = selectedIdRef.current !== organizationId;
    const selectedData =
      organizationId !== null && !selectedChanged
        ? await Promise.all([
            api.organizationMembers(organizationId),
            api.organizationInvitations(organizationId),
          ])
        : null;
    if (!alive.current || generation !== refreshGeneration.current) {
      return;
    }
    setOrganizations(list);
    setMyInvitations(myInvitationList);
    selectOrganization(organizationId);
    if (organizationId === null) {
      setMembers([]);
      setMemberRoleDrafts({});
      setOrgInvitations([]);
      setTransferUserId('');
    } else if (selectedData !== null) {
      applyMembers(selectedData[0].members, false);
      setOrgInvitations(selectedData[1]);
    }
    // The list already identifies the new active organization. Record it
    // before refreshing context so the active-change effect does not start a
    // second refresh for the same change.
    lastActiveOrganizationId.current = activeIdFromList;
    if (refreshIdentity) {
      await refreshContext();
    }
  };

  useEffect(() => {
    const nextActiveOrganizationId = organizationContext.activeOrganizationId;
    if (lastActiveOrganizationId.current === nextActiveOrganizationId) {
      return;
    }
    lastActiveOrganizationId.current = nextActiveOrganizationId;
    if (nextActiveOrganizationId === null) {
      return;
    }
    const request = refreshOrgData(nextActiveOrganizationId, false);
    const generation = refreshGeneration.current;
    void request.catch((cause) => {
      if (alive.current && generation === refreshGeneration.current) {
        setError(errorState(cause));
      }
    });
  }, [organizationContext.activeOrganizationId]);

  const run = async (
    key: string,
    action: () => Promise<void>,
    successMessage?: string,
  ) => {
    setBusy(key);
    setError(null);
    setNotice(null);
    try {
      await action();
      if (successMessage) {
        setNotice(successMessage);
      }
    } catch (cause) {
      setError(errorState(cause));
    } finally {
      setBusy(null);
    }
  };

  const canCreateOrganization = can('organization.create', 'admin');

  const createOrganization = () =>
    run(
      'create-organization',
      async () => {
        if (!createName.trim()) {
          throw new Error('An organization name is required.');
        }
        const created = await api.createOrganization({
          name: createName.trim(),
          description: createDescription.trim(),
        });
        setCreateName('');
        setCreateDescription('');
        await refreshOrgData(created.organizationId);
      },
      'Organization created. It is now the active organization.',
    );

  const respondInvitation = (invitationId: string, accept: boolean) =>
    run(
      `${accept ? 'accept' : 'reject'}:${invitationId}`,
      async () => {
        if (accept) {
          await api.acceptInvitation(invitationId);
        } else {
          await api.rejectInvitation(invitationId);
        }
        await refreshOrgData();
      },
      accept
        ? 'Invitation accepted. Select the organization to use it.'
        : 'Invitation rejected.',
    );

  const switchOrganization = (organization: Organization) =>
    run(
      `switch:${organization.organizationId}`,
      async () => {
        const previousActiveOrganizationId = lastActiveOrganizationId.current;
        lastActiveOrganizationId.current = organization.organizationId;
        try {
          await organizationContext.switchOrganization(
            organization.organizationId,
          );
        } catch (cause) {
          lastActiveOrganizationId.current = previousActiveOrganizationId;
          throw cause;
        }
        await refreshOrgData(organization.organizationId, false);
      },
      `Active organization changed to ${organization.name}.`,
    );

  const updateProfile = () =>
    run(
      'update-profile',
      async () => {
        if (!selected) {
          return;
        }
        if (!profileName.trim()) {
          throw new Error('An organization name is required.');
        }
        await api.updateOrganization(selected.organizationId, {
          name: profileName.trim(),
          description: profileDescription.trim(),
        });
        await refreshOrgData(selected.organizationId);
      },
      'Organization profile saved.',
    );

  const changeLifecycle = (
    action: 'disable' | 'enable' | 'remove',
  ) => {
    if (!selected) {
      return Promise.resolve();
    }
    const messages = {
      disable: 'Organization disabled.',
      enable: 'Organization enabled.',
      remove: 'Organization removed.',
    } as const;
    return run(
      `lifecycle:${action}`,
      async () => {
        if (action === 'disable') {
          await api.disableOrganization(selected.organizationId);
        } else if (action === 'enable') {
          await api.enableOrganization(selected.organizationId);
        } else {
          await api.removeOrganization(selected.organizationId);
        }
        await refreshOrgData(
          action === 'remove' ? undefined : selected.organizationId,
        );
      },
      messages[action],
    );
  };

  const saveMemberRoles = (member: OrganizationMember) =>
    run(
      `roles:${member.userId}`,
      async () => {
        if (!selected) {
          return;
        }
        const roles = memberRoleDrafts[member.userId] ?? [];
        if (roles.length === 0) {
          throw new Error('Select at least one role, or remove the member.');
        }
        await api.setOrganizationMemberRoles(
          selected.organizationId,
          member.userId,
          roles,
        );
        await loadMembers(selected.organizationId);
        await refreshContext();
      },
      `Roles saved for ${member.displayName}.`,
    );

  const removeMember = (member: OrganizationMember) =>
    run(
      `remove-member:${member.userId}`,
      async () => {
        if (!selected) {
          return;
        }
        await api.removeOrganizationMember(
          selected.organizationId,
          member.userId,
        );
        await loadMembers(selected.organizationId);
        await refreshContext();
      },
      `${member.displayName} was removed.`,
    );

  const createUser = () =>
    run(
      'create-user',
      async () => {
        if (!selected) {
          return;
        }
        if (
          !userDisplayName.trim() ||
          !userLoginName.trim() ||
          userPassword.length < 12
        ) {
          throw new Error(
            'A display name, login name and 12 character password are required.',
          );
        }
        await api.createOrganizationUser(selected.organizationId, {
          displayName: userDisplayName.trim(),
          loginName: userLoginName.trim(),
          password: userPassword,
          roles: [userRole],
        });
        setUserDisplayName('');
        setUserLoginName('');
        setUserPassword('');
        await loadMembers(selected.organizationId);
      },
      'User created and added to the organization.',
    );

  const inviteMember = () =>
    run(
      'invite-member',
      async () => {
        if (!selected) {
          return;
        }
        if (!inviteLoginName.trim()) {
          throw new Error('A login name is required.');
        }
        if (inviteRoles.length === 0) {
          throw new Error('Select at least one invitation role.');
        }
        await api.inviteToOrganization(selected.organizationId, {
          loginName: inviteLoginName.trim(),
          roles: inviteRoles,
        });
        setInviteLoginName('');
        await loadOrgInvitations(selected.organizationId);
      },
      'Invitation created.',
    );

  const revokeInvitation = (invitationId: string) =>
    run(
      `revoke-invitation:${invitationId}`,
      async () => {
        if (!selected) {
          return;
        }
        await api.revokeOrganizationInvitation(
          selected.organizationId,
          invitationId,
        );
        await loadOrgInvitations(selected.organizationId);
      },
      'Invitation revoked.',
    );

  const transferOwnership = () =>
    run(
      'transfer-ownership',
      async () => {
        if (!selected) {
          return;
        }
        if (!transferUserId) {
          throw new Error('Select a new owner from the members.');
        }
        await api.transferOrganizationOwnership(selected.organizationId, {
          newOwnerUserId: transferUserId,
          previousOwnerRole,
        });
        await refreshOrgData(selected.organizationId);
      },
      'Organization ownership transferred.',
    );

  const allow = (permission: string) =>
    selected?.permissions.includes(permission) ?? false;

  const nonOwnerMembers = members.filter((member) => !member.isOwner);

  return (
    <section className="page">
      <PageHeader
        title="Organizations"
        description="Create organizations, switch the active organization, and manage membership."
      />

      {error !== null && <ErrorNotice error={error} />}
      {notice && (
        <p className="notice" role="status">
          {notice}
        </p>
      )}

      {loading ? (
        <LoadingState label="Loading organizations…" />
      ) : (
        <>
          <section className="card" aria-labelledby="invitations-heading">
            <h2 id="invitations-heading" tabIndex={-1}>
              Your invitations
            </h2>
            {myInvitations.length === 0 ? (
              <EmptyState>There are no pending invitations.</EmptyState>
            ) : (
              <ul className="list">
                {myInvitations.map((invitation) => (
                  <li key={invitation.invitationId} className="list-item">
                    <div>
                      <strong>{invitation.organizationName}</strong>
                      <p className="muted">
                        Roles: {invitation.roles.join(', ')}
                      </p>
                    </div>
                    <div className="actions">
                      <BusyButton
                        className="primary"
                        busy={busy === `accept:${invitation.invitationId}`}
                        busyLabel="Accepting…"
                        onClick={() =>
                          void respondInvitation(invitation.invitationId, true)
                        }
                      >
                        Accept
                      </BusyButton>
                      <BusyButton
                        busy={busy === `reject:${invitation.invitationId}`}
                        busyLabel="Rejecting…"
                        onClick={() =>
                          void respondInvitation(
                            invitation.invitationId,
                            false,
                          )
                        }
                      >
                        Reject
                      </BusyButton>
                    </div>
                  </li>
                ))}
              </ul>
            )}
          </section>

          <section className="card" aria-labelledby="organizations-heading">
            <h2 id="organizations-heading" tabIndex={-1}>
              Your organizations
            </h2>
            {organizations.length === 0 ? (
              <EmptyState>You do not have access to any organizations.</EmptyState>
            ) : (
              <ul className="list">
                {organizations.map((organization) => (
                  <li
                    key={organization.organizationId}
                    className="list-item"
                  >
                    <div>
                      <strong>{organization.name}</strong>
                      <p className="muted">
                        {organization.status}
                        {organization.description
                          ? ` — ${organization.description}`
                          : ''}
                      </p>
                      <p className="muted">
                        Roles:{' '}
                        {organization.roles.length > 0
                          ? organization.roles.join(', ')
                          : 'none'}
                      </p>
                    </div>
                    <div className="actions">
                      {organization.isActive && (
                        <span className="badge">Active</span>
                      )}
                      {organization.status === 'active' &&
                        !organization.isActive && (
                          <BusyButton
                            busy={
                              busy === `switch:${organization.organizationId}`
                            }
                            busyLabel="Switching…"
                            onClick={() => void switchOrganization(organization)}
                          >
                            Make active
                          </BusyButton>
                        )}
                      <button
                        type="button"
                        className={
                          organization.organizationId === selectedId
                            ? 'primary'
                            : undefined
                        }
                        onClick={() =>
                          selectOrganization(organization.organizationId)
                        }
                      >
                        {organization.organizationId === selectedId
                          ? 'Selected'
                          : 'Manage'}
                      </button>
                    </div>
                  </li>
                ))}
              </ul>
            )}
          </section>

          {canCreateOrganization ? (
            <form
              className="card"
              aria-labelledby="create-organization-heading"
              onSubmit={(event) => {
                event.preventDefault();
                void createOrganization();
              }}
            >
              <h2 id="create-organization-heading">Create organization</h2>
              <label className="field">
                <span>Organization name</span>
                <input
                  required
                  maxLength={120}
                  value={createName}
                  onChange={(event) => setCreateName(event.target.value)}
                />
              </label>
              <label className="field">
                <span>Description</span>
                <textarea
                  rows={2}
                  maxLength={500}
                  value={createDescription}
                  onChange={(event) =>
                    setCreateDescription(event.target.value)
                  }
                />
              </label>
              <BusyButton
                type="submit"
                className="primary"
                busy={busy === 'create-organization'}
                busyLabel="Creating…"
              >
                Create organization
              </BusyButton>
            </form>
          ) : (
            <PermissionDenied>
              {permissionRequiredText(
                'Creating an organization',
                'organization.create',
                permissions,
              ) ?? 'Creating an organization needs a human session.'}
            </PermissionDenied>
          )}

          {selected === null ? (
            <EmptyState>Select an organization to manage its settings.</EmptyState>
          ) : (
            <>
              <section className="card" aria-labelledby="profile-heading">
                <h2 id="profile-heading" tabIndex={-1}>
                  Organization profile
                </h2>
                <p className="muted">
                  {selected.name} — {selected.status}
                  {selected.isActive ? ' (active)' : ''}
                </p>
                {allow('organization.update') ? (
                  <form
                    onSubmit={(event) => {
                      event.preventDefault();
                      void updateProfile();
                    }}
                  >
                    <label className="field">
                      <span>Profile name</span>
                      <input
                        required
                        maxLength={120}
                        value={profileName}
                        onChange={(event) =>
                          setProfileName(event.target.value)
                        }
                      />
                    </label>
                    <label className="field">
                      <span>Profile description</span>
                      <textarea
                        rows={2}
                        maxLength={500}
                        value={profileDescription}
                        onChange={(event) =>
                          setProfileDescription(event.target.value)
                        }
                      />
                    </label>
                    <BusyButton
                      type="submit"
                      className="primary"
                      busy={busy === 'update-profile'}
                      busyLabel="Saving…"
                    >
                      Save organization profile
                    </BusyButton>
                  </form>
                ) : (
                  <PermissionDenied>
                    {permissionRequiredText(
                      'Updating the organization profile',
                      'organization.update',
                      selected.permissions,
                    ) ?? 'You cannot update this organization.'}
                  </PermissionDenied>
                )}
                {allow('organization.remove') && (
                  <div className="actions">
                    {selected.status === 'active' && (
                      <BusyButton
                        busy={busy === 'lifecycle:disable'}
                        busyLabel="Disabling…"
                        onClick={() => void changeLifecycle('disable')}
                      >
                        Disable organization
                      </BusyButton>
                    )}
                    {selected.status === 'disabled' && (
                      <BusyButton
                        busy={busy === 'lifecycle:enable'}
                        busyLabel="Enabling…"
                        onClick={() => void changeLifecycle('enable')}
                      >
                        Enable organization
                      </BusyButton>
                    )}
                    {selected.organizationId !== 'org_local' && (
                      <BusyButton
                        className="danger"
                        busy={busy === 'lifecycle:remove'}
                        busyLabel="Removing…"
                        onClick={() => void changeLifecycle('remove')}
                      >
                        Remove organization
                      </BusyButton>
                    )}
                  </div>
                )}
              </section>

              <section className="card" aria-labelledby="members-heading">
                <h2 id="members-heading" tabIndex={-1}>
                  Members and roles
                </h2>
                {allow('organization.members.read') ? (
                  members.length === 0 ? (
                    <EmptyState>No members were found.</EmptyState>
                  ) : (
                    <ul className="list">
                      {members.map((member) => (
                        <li key={member.userId} className="list-item">
                          <div>
                            <strong>{member.displayName}</strong>
                            <p className="muted">
                              {member.loginName ?? member.userId} —{' '}
                              {member.status ?? 'active'}
                              {member.isOwner ? ' — owner' : ''}
                            </p>
                            {!member.isOwner &&
                              allow('organization.members.manage') && (
                                <RoleSelector
                                  legend="Member roles"
                                  roles={memberRoleDrafts[member.userId] ?? []}
                                  onChange={(roles) =>
                                    setMemberRoleDrafts((current) => ({
                                      ...current,
                                      [member.userId]: roles,
                                    }))
                                  }
                                />
                              )}
                          </div>
                          {!member.isOwner &&
                            allow('organization.members.manage') && (
                              <div className="actions">
                                <BusyButton
                                  busy={
                                    busy === `roles:${member.userId}`
                                  }
                                  busyLabel="Saving…"
                                  onClick={() => void saveMemberRoles(member)}
                                >
                                  Save roles
                                </BusyButton>
                                <BusyButton
                                  className="danger"
                                  busy={
                                    busy === `remove-member:${member.userId}`
                                  }
                                  busyLabel="Removing…"
                                  onClick={() => void removeMember(member)}
                                >
                                  Remove member
                                </BusyButton>
                              </div>
                            )}
                        </li>
                      ))}
                    </ul>
                  )
                ) : (
                  <PermissionDenied>
                    {permissionRequiredText(
                      'Reading organization members',
                      'organization.members.read',
                      selected.permissions,
                    ) ?? 'You cannot read the members of this organization.'}
                  </PermissionDenied>
                )}

                {allow('organization.members.manage') && (
                  <form
                    onSubmit={(event) => {
                      event.preventDefault();
                      void createUser();
                    }}
                  >
                    <h3>Create local user</h3>
                    <label className="field">
                      <span>Display name</span>
                      <input
                        required
                        maxLength={120}
                        value={userDisplayName}
                        onChange={(event) =>
                          setUserDisplayName(event.target.value)
                        }
                      />
                    </label>
                    <label className="field">
                      <span>Login name</span>
                      <input
                        required
                        maxLength={64}
                        value={userLoginName}
                        onChange={(event) =>
                          setUserLoginName(event.target.value)
                        }
                      />
                    </label>
                    <label className="field">
                      <span>Password</span>
                      <input
                        required
                        type="password"
                        minLength={12}
                        value={userPassword}
                        onChange={(event) =>
                          setUserPassword(event.target.value)
                        }
                      />
                    </label>
                    <label className="field">
                      <span>New user role</span>
                      <select
                        value={userRole}
                        onChange={(event) => setUserRole(event.target.value)}
                      >
                        {ASSIGNABLE_ROLES.map((role) => (
                          <option key={role} value={role}>
                            {role}
                          </option>
                        ))}
                      </select>
                    </label>
                    <BusyButton
                      type="submit"
                      className="primary"
                      busy={busy === 'create-user'}
                      busyLabel="Creating…"
                    >
                      Create local user
                    </BusyButton>
                  </form>
                )}
              </section>

              <section className="card" aria-labelledby="org-invitations-heading">
                <h2 id="org-invitations-heading" tabIndex={-1}>
                  Member invitations
                </h2>
                {allow('organization.members.manage') && (
                  <form
                    onSubmit={(event) => {
                      event.preventDefault();
                      void inviteMember();
                    }}
                  >
                    <label className="field">
                      <span>Invite login name</span>
                      <input
                        required
                        maxLength={64}
                        value={inviteLoginName}
                        onChange={(event) =>
                          setInviteLoginName(event.target.value)
                        }
                      />
                    </label>
                    <RoleSelector
                      legend="Invitation roles"
                      roles={inviteRoles}
                      onChange={setInviteRoles}
                    />
                    <BusyButton
                      type="submit"
                      className="primary"
                      busy={busy === 'invite-member'}
                      busyLabel="Inviting…"
                    >
                      Invite member
                    </BusyButton>
                  </form>
                )}
                {allow('organization.members.read') ? (
                  orgInvitations.length === 0 ? (
                    <EmptyState>No invitations were found.</EmptyState>
                  ) : (
                    <ul className="list">
                      {orgInvitations.map((invitation) => (
                        <li
                          key={invitation.invitationId}
                          className="list-item"
                        >
                          <div>
                            <strong>
                              {invitation.invitedDisplayName ||
                                invitation.invitedUserId}
                            </strong>
                            <p className="muted">
                              {invitation.invitedLoginName
                                ? `${invitation.invitedLoginName} — `
                                : ''}
                              {invitation.status} —{' '}
                              {invitation.roles.join(', ')}
                            </p>
                          </div>
                          {invitation.status === 'pending' &&
                            allow('organization.members.manage') && (
                              <div className="actions">
                                <BusyButton
                                  className="danger"
                                  busy={
                                    busy ===
                                    `revoke-invitation:${invitation.invitationId}`
                                  }
                                  busyLabel="Revoking…"
                                  onClick={() =>
                                    void revokeInvitation(
                                      invitation.invitationId,
                                    )
                                  }
                                >
                                  Revoke invitation
                                </BusyButton>
                              </div>
                            )}
                        </li>
                      ))}
                    </ul>
                  )
                ) : (
                  <EmptyState>
                    You cannot read invitations for this organization.
                  </EmptyState>
                )}
              </section>

              {allow('organization.ownership.transfer') && (
                <section className="card" aria-labelledby="ownership-heading">
                  <h2 id="ownership-heading" tabIndex={-1}>
                    Transfer ownership
                  </h2>
                  {nonOwnerMembers.length === 0 ? (
                    <EmptyState>
                      Add another active member before transferring ownership.
                    </EmptyState>
                  ) : (
                    <form
                      onSubmit={(event) => {
                        event.preventDefault();
                        void transferOwnership();
                      }}
                    >
                      <label className="field">
                        <span>New owner</span>
                        <select
                          value={transferUserId}
                          onChange={(event) =>
                            setTransferUserId(event.target.value)
                          }
                        >
                          <option value="">Select a member</option>
                          {nonOwnerMembers.map((member) => (
                            <option key={member.userId} value={member.userId}>
                              {member.displayName}
                            </option>
                          ))}
                        </select>
                      </label>
                      <label className="field">
                        <span>Previous owner role</span>
                        <select
                          value={previousOwnerRole}
                          onChange={(event) =>
                            setPreviousOwnerRole(event.target.value)
                          }
                        >
                          {ASSIGNABLE_ROLES.map((role) => (
                            <option key={role} value={role}>
                              {role}
                            </option>
                          ))}
                        </select>
                      </label>
                      <BusyButton
                        type="submit"
                        className="primary"
                        busy={busy === 'transfer-ownership'}
                        busyLabel="Transferring…"
                      >
                        Transfer ownership
                      </BusyButton>
                    </form>
                  )}
                </section>
              )}
            </>
          )}
        </>
      )}
    </section>
  );
}

export default OrganizationsPage;
