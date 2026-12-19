import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useState,
  type ReactNode,
} from 'react';
import { api, type Me } from '../api/client';

export type OrganizationSummary = NonNullable<Me['organizations']>[number];

export interface OrganizationContextValue {
  organizations: OrganizationSummary[];
  activeOrganizationId: string | null;
  activeOrganization: OrganizationSummary | null;
  switching: string | null;
  refresh: () => Promise<void>;
  switchOrganization: (organizationId: string) => Promise<void>;
}

const fallbackValue: OrganizationContextValue = {
  organizations: [],
  activeOrganizationId: null,
  activeOrganization: null,
  switching: null,
  refresh: async () => undefined,
  switchOrganization: async (organizationId) => {
    await api.setActiveOrganization(organizationId);
  },
};

const OrganizationContext =
  createContext<OrganizationContextValue>(fallbackValue);

function activeIdOf(identity: Me | null): string | null {
  if (typeof identity?.activeOrganizationId === 'string') {
    return identity.activeOrganizationId;
  }
  return (
    identity?.organizations?.find((organization) => organization.isActive)
      ?.organizationId ?? null
  );
}

export function OrganizationProvider({
  identity,
  onIdentityChange,
  children,
}: {
  identity: Me | null;
  onIdentityChange?: (identity: Me) => void;
  children: ReactNode;
}) {
  const [organizations, setOrganizations] = useState<OrganizationSummary[]>(
    identity?.organizations ?? [],
  );
  const [activeOrganizationId, setActiveOrganizationId] = useState<
    string | null
  >(activeIdOf(identity));
  const [switching, setSwitching] = useState<string | null>(null);

  useEffect(() => {
    setOrganizations(identity?.organizations ?? []);
    setActiveOrganizationId(activeIdOf(identity));
  }, [identity]);

  const refresh = useCallback(async () => {
    const next = await api.me();
    setOrganizations(next.organizations ?? []);
    setActiveOrganizationId(activeIdOf(next));
    onIdentityChange?.(next);
  }, [onIdentityChange]);

  const switchOrganization = useCallback(
    async (organizationId: string) => {
      setSwitching(organizationId);
      try {
        await api.setActiveOrganization(organizationId);
        const next = await api.me();
        setOrganizations(next.organizations ?? []);
        setActiveOrganizationId(activeIdOf(next));
        onIdentityChange?.(next);
      } finally {
        setSwitching(null);
      }
    },
    [onIdentityChange],
  );

  const value = useMemo<OrganizationContextValue>(() => {
    const activeOrganization =
      organizations.find(
        (organization) => organization.organizationId === activeOrganizationId,
      ) ?? null;
    return {
      organizations,
      activeOrganizationId,
      activeOrganization,
      switching,
      refresh,
      switchOrganization,
    };
  }, [
    activeOrganizationId,
    organizations,
    refresh,
    switchOrganization,
    switching,
  ]);

  return (
    <OrganizationContext.Provider value={value}>
      {children}
    </OrganizationContext.Provider>
  );
}

export function useOrganization(): OrganizationContextValue {
  return useContext(OrganizationContext);
}
