import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { permissionRequiredText } from '../lib/permissions';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import { AgentsCard } from './organizations/AgentsCard';
import { CreateOrganizationCard } from './organizations/CreateOrganizationCard';
import { MembersCard } from './organizations/MembersCard';
import { OrganizationInvitationsCard } from './organizations/OrganizationInvitationsCard';
import { OrganizationProfileCard } from './organizations/OrganizationProfileCard';
import { OrganizationsCard } from './organizations/OrganizationsCard';
import { OwnershipCard } from './organizations/OwnershipCard';
import { PendingInvitationsCard } from './organizations/PendingInvitationsCard';
import { useOrganizationsActions } from './organizations/useOrganizationsActions';
import { useOrganizationsData } from './organizations/useOrganizationsData';

export function OrganizationsPage() {
  return (
    <SessionPermissionsBoundary>
      <OrganizationsPageContent />
    </SessionPermissionsBoundary>
  );
}

function OrganizationsPageContent() {
  const { permissions, can } = useSessionPermissions();
  const data = useOrganizationsData();
  const actions = useOrganizationsActions(data);
  const {
    organizations,
    selectedId,
    selected,
    members,
    memberRoleDrafts,
    setMemberRoleDrafts,
    orgInvitations,
    myInvitations,
    loading,
    error,
    notice,
    busy,
    transferUserId,
    setTransferUserId,
    selectOrganization,
    switchOrganization,
  } = data;
  const {
    createName,
    setCreateName,
    createDescription,
    setCreateDescription,
    profileName,
    setProfileName,
    profileDescription,
    setProfileDescription,
    inviteLoginName,
    setInviteLoginName,
    inviteRoles,
    setInviteRoles,
    userDisplayName,
    setUserDisplayName,
    userLoginName,
    setUserLoginName,
    userPassword,
    setUserPassword,
    userRole,
    setUserRole,
    previousOwnerRole,
    setPreviousOwnerRole,
    createOrganization,
    respondInvitation,
    updateProfile,
    changeLifecycle,
    saveMemberRoles,
    removeMember,
    createUser,
    inviteMember,
    revokeInvitation,
    transferOwnership,
  } = actions;

  const canCreateOrganization = can('organization.create', 'admin');
  const allow = (permission: string) =>
    selected?.permissions.includes(permission) ?? false;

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
          <PendingInvitationsCard
            invitations={myInvitations}
            busy={busy}
            onRespond={respondInvitation}
          />

          <OrganizationsCard
            organizations={organizations}
            selectedId={selectedId}
            busy={busy}
            onSwitch={switchOrganization}
            onSelect={selectOrganization}
          />

          {canCreateOrganization ? (
            <CreateOrganizationCard
              name={createName}
              description={createDescription}
              onNameChange={setCreateName}
              onDescriptionChange={setCreateDescription}
              onSubmit={createOrganization}
              busy={busy === 'create-organization'}
            />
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
            <EmptyState>
              Select an organization to manage its settings.
            </EmptyState>
          ) : (
            <>
              <OrganizationProfileCard
                organization={selected}
                busy={busy}
                canUpdate={allow('organization.update')}
                canRemove={allow('organization.remove')}
                profileName={profileName}
                profileDescription={profileDescription}
                onProfileNameChange={setProfileName}
                onProfileDescriptionChange={setProfileDescription}
                onUpdateProfile={updateProfile}
                onChangeLifecycle={changeLifecycle}
              />

              <MembersCard
                organization={selected}
                members={members}
                memberRoleDrafts={memberRoleDrafts}
                onRolesChange={(userId, roles) =>
                  setMemberRoleDrafts((current) => ({
                    ...current,
                    [userId]: roles,
                  }))
                }
                busy={busy}
                canRead={allow('organization.members.read')}
                canManage={allow('organization.members.manage')}
                onSaveRoles={saveMemberRoles}
                onRemoveMember={removeMember}
                onCreateUser={createUser}
                userDisplayName={userDisplayName}
                userLoginName={userLoginName}
                userPassword={userPassword}
                userRole={userRole}
                onUserDisplayNameChange={setUserDisplayName}
                onUserLoginNameChange={setUserLoginName}
                onUserPasswordChange={setUserPassword}
                onUserRoleChange={setUserRole}
              />

              <OrganizationInvitationsCard
                invitations={orgInvitations}
                busy={busy}
                canManage={allow('organization.members.manage')}
                canRead={allow('organization.members.read')}
                inviteLoginName={inviteLoginName}
                inviteRoles={inviteRoles}
                onInviteLoginNameChange={setInviteLoginName}
                onInviteRolesChange={setInviteRoles}
                onInvite={inviteMember}
                onRevoke={revokeInvitation}
              />

              <AgentsCard
                organization={selected}
                canRead={allow('organization.agents.read')}
                canManage={allow('organization.agents.manage')}
              />

              {allow('organization.ownership.transfer') && (
                <OwnershipCard
                  members={members}
                  transferUserId={transferUserId}
                  previousOwnerRole={previousOwnerRole}
                  onTransferUserIdChange={setTransferUserId}
                  onPreviousOwnerRoleChange={setPreviousOwnerRole}
                  onTransfer={transferOwnership}
                  busy={busy}
                />
              )}
            </>
          )}
        </>
      )}
    </section>
  );
}

export default OrganizationsPage;
