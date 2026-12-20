import { useEffect, useState } from 'react';
import { api, type OrganizationMember } from '../../api/client';
import type { OrganizationsData } from './useOrganizationsData';

export function useOrganizationsActions(data: OrganizationsData) {
  const {
    selected,
    memberRoleDrafts,
    transferUserId,
    refreshContext,
    refreshOrgData,
    loadMembers,
    loadOrgInvitations,
    run,
  } = data;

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
  const [previousOwnerRole, setPreviousOwnerRole] = useState('administrator');

  useEffect(() => {
    if (selected) {
      setProfileName(selected.name);
      setProfileDescription(selected.description ?? '');
    }
  }, [selected?.organizationId, selected?.name, selected?.description]);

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

  const changeLifecycle = (action: 'disable' | 'enable' | 'remove') => {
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

  return {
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
  };
}
