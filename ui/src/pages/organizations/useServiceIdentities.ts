import { useEffect, useRef, useState } from 'react';
import {
  ApiError,
  api,
  type ServiceIdentity,
  type ServiceIdentityCreateRequest,
} from '../../api/client';
import {
  errorState,
  messageError,
  type ErrorState,
} from '../../components/Feedback';

export type IssuedToken = {
  identityName: string;
  token: string;
  prefix: string;
  scopes: string[];
  expiresAt: string | null;
};

export function isAgentLinked(identity: ServiceIdentity) {
  return identity.agentId !== null && identity.agentId !== undefined && identity.agentId !== '';
}

export function useServiceIdentities({
  organizationId,
  canRead,
  canManage,
  onChanged,
}: {
  organizationId: string;
  canRead: boolean;
  canManage: boolean;
  onChanged?: () => void;
}) {
  const [identities, setIdentities] = useState<ServiceIdentity[]>([]);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [loading, setLoading] = useState(canRead);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [busy, setBusy] = useState<string | null>(null);
  const [refresh, setRefresh] = useState(0);
  const [issuedToken, setIssuedToken] = useState<IssuedToken | null>(null);
  const [revokeTarget, setRevokeTarget] = useState<ServiceIdentity | null>(null);
  const [editorSync, setEditorSync] = useState(0);

  const alive = useRef(true);
  const externalReload = useRef(false);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    setIdentities([]);
    setSelectedId(null);
    setIssuedToken(null);
    setLoadError(null);
    setActionError(null);
    setNotice(null);
    setRevokeTarget(null);
  }, [organizationId]);

  useEffect(() => {
    if (!canRead) {
      setIdentities([]);
      setLoading(false);
      return undefined;
    }
    let active = true;
    setLoading(true);
    setLoadError(null);
    api
      .serviceIdentities(organizationId)
      .then((list) => {
        if (!active || !alive.current) {
          return;
        }
        setIdentities(list);
        setSelectedId((current) =>
          current && list.some((item) => item.serviceIdentityId === current)
            ? current
            : (list[0]?.serviceIdentityId ?? null),
        );
        if (externalReload.current) {
          externalReload.current = false;
          setEditorSync((value) => value + 1);
        }
      })
      .catch((cause) => {
        if (active && alive.current) {
          setLoadError(errorState(cause, () => setRefresh((value) => value + 1)));
        }
      })
      .finally(() => {
        if (active && alive.current) {
          setLoading(false);
        }
      });
    return () => {
      active = false;
    };
  }, [organizationId, canRead, refresh]);

  const selected =
    identities.find((item) => item.serviceIdentityId === selectedId) ?? null;
  const selectedAgentLinked = selected !== null && isAgentLinked(selected);
  const selectedActive = selected?.status === 'active';
  const selectedEditable =
    canManage &&
    selected !== null &&
    !selectedAgentLinked &&
    selectedActive;

  const replaceIdentity = (next: ServiceIdentity) => {
    setIdentities((list) =>
      list.map((item) =>
        item.serviceIdentityId === next.serviceIdentityId ? next : item,
      ),
    );
  };

  const mutate = async (
    key: string,
    action: () => Promise<void>,
    successMessage?: string,
  ) => {
    if (busy !== null) {
      return false;
    }
    setBusy(key);
    setActionError(null);
    setNotice(null);
    try {
      await action();
      if (alive.current) {
        if (successMessage) {
          setNotice(successMessage);
        }
        onChanged?.();
      }
      return true;
    } catch (cause) {
      if (alive.current) {
        setActionError(errorState(cause));
        if (
          cause instanceof ApiError &&
          (cause.status === 403 || cause.status === 409)
        ) {
          if (key.startsWith('update:') || key.startsWith('roles:')) {
            externalReload.current = true;
          }
          setRefresh((value) => value + 1);
        }
      }
      return false;
    } finally {
      if (alive.current) {
        setBusy(null);
      }
    }
  };

  const selectIdentity = (serviceIdentityId: string) => {
    setSelectedId(serviceIdentityId);
    setIssuedToken(null);
    setNotice(null);
    setActionError(null);
  };

  const createIdentity = async (
    body: ServiceIdentityCreateRequest,
  ): Promise<boolean> => {
    if (!canManage || busy !== null) {
      return false;
    }
    return mutate(
      'create',
      async () => {
        const created = await api.createServiceIdentity(organizationId, body);
        if (!alive.current) {
          return;
        }
        setIssuedToken({
          identityName: created.name,
          token: created.token,
          prefix: created.tokenPrefix,
          scopes: created.scopes,
          expiresAt: created.expiresAt ?? null,
        });
        setSelectedId(created.serviceIdentityId);
        setRefresh((value) => value + 1);
      },
      'Service identity created.',
    );
  };

  const saveIdentity = (
    identity: ServiceIdentity,
    name: string,
    description: string,
  ) => {
    if (busy !== null) {
      return;
    }
    void mutate(
      `update:${identity.serviceIdentityId}`,
      async () => {
        const updated = await api.updateServiceIdentity(
          organizationId,
          identity.serviceIdentityId,
          { name, description },
        );
        if (alive.current) {
          replaceIdentity(updated);
        }
      },
      'Service identity saved.',
    );
  };

  const saveRoles = (identity: ServiceIdentity, roles: string[]) => {
    if (busy !== null) {
      return;
    }
    void mutate(
      `roles:${identity.serviceIdentityId}`,
      async () => {
        await api.setServiceIdentityRoles(
          organizationId,
          identity.serviceIdentityId,
          roles,
        );
        if (alive.current) {
          setRefresh((value) => value + 1);
        }
      },
      'Service identity roles saved.',
    );
  };

  const rotateToken = (identity: ServiceIdentity) => {
    if (!canManage || isAgentLinked(identity) || busy !== null) {
      return;
    }
    void mutate(
      `rotate:${identity.serviceIdentityId}`,
      async () => {
        const rotated = await api.rotateServiceIdentityToken(
          organizationId,
          identity.serviceIdentityId,
          {},
        );
        if (!alive.current) {
          return;
        }
        setIssuedToken({
          identityName: identity.name,
          token: rotated.token,
          prefix: rotated.prefix,
          scopes: rotated.scopes,
          expiresAt: rotated.expiresAt ?? null,
        });
        setRefresh((value) => value + 1);
      },
      'Service identity token rotated.',
    );
  };

  const revokeIdentity = async () => {
    const target = revokeTarget;
    if (!target || busy !== null) {
      return;
    }
    if (isAgentLinked(target)) {
      setActionError(
        messageError(
          'Agent-linked service identities must be managed through the Agents section.',
        ),
      );
      setRevokeTarget(null);
      return;
    }
    await mutate(
      `revoke:${target.serviceIdentityId}`,
      async () => {
        await api.revokeServiceIdentity(
          organizationId,
          target.serviceIdentityId,
        );
        if (alive.current) {
          if (selectedId === target.serviceIdentityId) {
            setIssuedToken(null);
          }
          setRefresh((value) => value + 1);
        }
      },
      'Service identity revoked.',
    );
    if (alive.current) {
      setRevokeTarget(null);
    }
  };

  return {
    identities,
    selected,
    selectedAgentLinked,
    selectedActive,
    selectedEditable,
    loading,
    loadError,
    actionError,
    setActionError,
    notice,
    busy,
    issuedToken,
    setIssuedToken,
    revokeTarget,
    setRevokeTarget,
    editorSync,
    mutate,
    selectIdentity,
    createIdentity,
    saveIdentity,
    saveRoles,
    rotateToken,
    revokeIdentity,
  };
}
