import {
  createContext,
  useContext,
  useEffect,
  useMemo,
  useState,
  type ReactNode,
} from 'react';
import { api } from '../api/client';
import { canUseSelfService, hasPermission } from './permissions';

export type SessionIdentity = {
  actor?: string;
  mode?: string;
  scopes: string[];
  permissions?: string[];
  principalType?: string;
  userId?: string | null;
  activeOrganizationId?: string | null;
};

export interface SessionPermissionsValue {
  identity: SessionIdentity | null;
  actor: string | null;
  scopes: string[] | null;
  permissions: string[] | null;
  can: (permission: string, fallbackScope?: string) => boolean;
  selfService: boolean;
}

const SessionPermissionsContext =
  createContext<SessionPermissionsValue | null>(null);

function valueFor(
  identity: SessionIdentity | null,
): SessionPermissionsValue {
  const scopes = Array.isArray(identity?.scopes) ? identity.scopes : null;
  const permissions = Array.isArray(identity?.permissions)
    ? identity.permissions
    : null;
  return {
    identity,
    actor: typeof identity?.actor === 'string' ? identity.actor : null,
    scopes,
    permissions,
    can: (permission, fallbackScope) =>
      hasPermission(permissions, scopes, permission, fallbackScope),
    selfService: canUseSelfService(identity?.principalType, scopes),
  };
}

export function SessionPermissionsProvider({
  identity,
  children,
}: {
  identity: SessionIdentity | null;
  children: ReactNode;
}) {
  const value = useMemo(() => valueFor(identity), [identity]);
  return (
    <SessionPermissionsContext.Provider value={value}>
      {children}
    </SessionPermissionsContext.Provider>
  );
}

/**
 * Gives direct page renders their own session load. Inside the app, the
 * provider above already holds the single /api/auth/me result.
 */
export function SessionPermissionsBoundary({
  children,
}: {
  children: ReactNode;
}) {
  const inherited = useContext(SessionPermissionsContext);
  const [identity, setIdentity] = useState<SessionIdentity | null>(null);

  useEffect(() => {
    if (inherited !== null) {
      return;
    }
    let active = true;
    api
      .me()
      .then((next) => {
        if (active) {
          setIdentity(next);
        }
      })
      .catch(() => {
        // Keep legacy scope fallback when the session cannot be read.
      });
    return () => {
      active = false;
    };
  }, [inherited]);

  if (inherited !== null) {
    return children;
  }
  return (
    <SessionPermissionsProvider identity={identity}>
      {children}
    </SessionPermissionsProvider>
  );
}

export function useSessionPermissions(): SessionPermissionsValue {
  const value = useContext(SessionPermissionsContext);
  if (value === null) {
    throw new Error(
      'useSessionPermissions needs SessionPermissionsProvider or SessionPermissionsBoundary',
    );
  }
  return value;
}
