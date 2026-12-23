import { useEffect, useRef, useState } from 'react';
import {
  api,
  type Organization,
  type OrganizationInvitation,
  type OrganizationMember,
} from '../../api/client';
import { errorState, type ErrorState } from '../../components/Feedback';
import { useOrganization } from '../../lib/organizationContext';
import {
  draftRolesForMembers,
  firstNonOwnerUserId,
  resolveSelectedOrganizationId,
} from './helpers';

export function useOrganizationsData() {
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
  const [errorHelp, setErrorHelp] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [transferUserId, setTransferUserId] = useState('');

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
    setMemberRoleDrafts(draftRolesForMembers(nextMembers));
    const firstNonOwner = firstNonOwnerUserId(nextMembers);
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
  ): string | null =>
    resolveSelectedOrganizationId(
      list,
      preferredId ?? selectedIdRef.current,
    );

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
    setErrorHelp(null);
    Promise.all([api.organizations(), api.myInvitations()])
      .then(([list, invitations]) => {
        if (!active || generation !== refreshGeneration.current) {
          return;
        }
        setOrganizations(list);
        setMyInvitations(invitations);
        const organizationId = resolveSelectedId(list);
        selectOrganization(organizationId);
      })
      .catch((cause) => {
        if (active && generation === refreshGeneration.current) {
          setError(errorState(cause));
          setErrorHelp(
            'Check that the host is reachable and your session is valid, then reload organizations.',
          );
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
          setErrorHelp(
            'Check that the organization is still available to your session, then reload organizations.',
          );
        }
      });
    return () => {
      active = false;
    };
  }, [selectedId]);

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
        setErrorHelp(
          'Check that the organization is still available to your session, then reload organizations.',
        );
      }
    });
  }, [organizationContext.activeOrganizationId]);

  const run = async (
    key: string,
    action: () => Promise<void>,
    successMessage?: string,
    failureHint?: string,
  ) => {
    setBusy(key);
    setError(null);
    setErrorHelp(null);
    setNotice(null);
    try {
      await action();
      if (successMessage) {
        setNotice(successMessage);
      }
    } catch (cause) {
      setError(errorState(cause));
      setErrorHelp(
        failureHint ??
          'Reload organizations to check the current state, then try again.',
      );
    } finally {
      setBusy(null);
    }
  };

  const reloadOrganizations = async () => {
    setBusy('reload-organizations');
    setError(null);
    setErrorHelp(null);
    setNotice(null);
    try {
      await refreshOrgData(selectedIdRef.current ?? undefined, true);
    } catch (cause) {
      setError(errorState(cause));
      setErrorHelp(
        'Check that the host is reachable and your session is valid, then try again.',
      );
    } finally {
      setBusy(null);
    }
  };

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
      'Check that the organization is still active and accessible to your session, then try again. The previous active organization stays unchanged.',
    );

  return {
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
    errorHelp,
    notice,
    busy,
    transferUserId,
    setTransferUserId,
    selectOrganization,
    resolveSelectedId,
    loadMembers,
    loadOrgInvitations,
    refreshContext,
    refreshOrgData,
    reloadOrganizations,
    run,
    switchOrganization,
  };
}

export type OrganizationsData = ReturnType<typeof useOrganizationsData>;
