import { useRef, useState, type Dispatch, type SetStateAction } from 'react';
import {
  api,
  type ProviderCredentialStatus,
  type ProviderModel,
  type ProviderSettings,
  type ProviderSettingsList,
  type ProviderVerification,
} from '../api/client';
import {
  errorState,
  messageError,
  type ErrorState,
} from '../components/Feedback';
import { credentialError } from './connections';
import { modelStateLabel } from './hostOperations';
import { providerActionKeys } from './providerActionKeys';
import { useAlive } from './useAsyncLoad';

interface ProviderActionOptions {
  clearMessages?: boolean;
  validate?: () => boolean;
  onError?: (cause: unknown) => void;
  onFinally?: () => void;
}

export function useProviderActions({
  setData,
}: {
  setData: Dispatch<SetStateAction<ProviderSettingsList | null>>;
}) {
  const alive = useAlive();
  const busyRef = useRef(false);
  const [busyKey, setBusyKey] = useState<string | null>(null);
  const [actionError, setActionError] = useState<ErrorState | null>(null);
  const [actionSuccess, setActionSuccess] = useState<string | null>(null);
  const [endpoints, setEndpoints] = useState<Record<string, string>>({});
  const [credentials, setCredentials] = useState<Record<string, string>>({});
  const [removeTarget, setRemoveTarget] = useState<ProviderSettings | null>(
    null,
  );
  const [verifications, setVerifications] = useState<
    Record<string, ProviderVerification>
  >({});
  const [modelsByProvider, setModelsByProvider] = useState<
    Record<string, ProviderModel[] | undefined>
  >({});
  const [modelErrors, setModelErrors] = useState<
    Record<string, ErrorState | null | undefined>
  >({});

  const updateProviderRow = (updated: ProviderSettings) => {
    setData((current) =>
      current
        ? {
            providers: current.providers.map((provider) =>
              provider.providerId === updated.providerId ? updated : provider,
            ),
          }
        : current,
    );
  };

  const clearVerification = (providerId: string) => {
    setVerifications((current) => {
      const next = { ...current };
      delete next[providerId];
      return next;
    });
  };

  const updateCredentialRow = (
    providerId: string,
    status: ProviderCredentialStatus,
  ) => {
    setData((current) =>
      current
        ? {
            providers: current.providers.map((provider) =>
              provider.providerId === providerId
                ? {
                    ...provider,
                    verified: false,
                    apiKeySet: status.apiKeySet,
                    apiKeySource: status.apiKeySource,
                    restartRequired: status.restartRequired,
                    warning: status.warning,
                  }
                : provider,
            ),
          }
        : current,
    );
  };

  const runProviderAction = async (
    key: string,
    action: () => Promise<void>,
    options: ProviderActionOptions = {},
  ) => {
    if (busyRef.current || !alive.current) {
      return;
    }
    if (options.validate && !options.validate()) {
      return;
    }
    busyRef.current = true;
    setBusyKey(key);
    if (options.clearMessages !== false) {
      setActionError(null);
      setActionSuccess(null);
    }
    try {
      await action();
    } catch (cause) {
      if (alive.current) {
        if (options.onError) {
          options.onError(cause);
        } else {
          setActionError(errorState(cause));
        }
      }
    } finally {
      if (alive.current) {
        options.onFinally?.();
      }
      busyRef.current = false;
      if (alive.current) {
        setBusyKey(null);
      }
    }
  };

  const verify = (providerId: string) =>
    runProviderAction(providerActionKeys.verify(providerId), async () => {
      const result = await api.verifyProvider(
        providerId,
        endpoints[providerId]?.trim() || undefined,
      );
      if (!alive.current) {
        return;
      }
      setVerifications((current) => ({ ...current, [providerId]: result }));
      setData((current) =>
        current
          ? {
              providers: current.providers.map((provider) =>
                provider.providerId === providerId
                  ? { ...provider, verified: true }
                  : provider,
              ),
            }
          : current,
      );
      setActionSuccess(`Provider ${providerId} verified.`);
    });

  const toggle = (provider: ProviderSettings) =>
    runProviderAction(providerActionKeys.toggle(provider.providerId), async () => {
      const updated = await api.updateProvider(provider.providerId, {
        enabled: !provider.enabled,
      });
      if (!alive.current) {
        return;
      }
      updateProviderRow(updated);
      if (!updated.enabled) {
        setModelsByProvider((current) => {
          const next = { ...current };
          delete next[provider.providerId];
          return next;
        });
        setModelErrors((current) => ({
          ...current,
          [provider.providerId]: null,
        }));
      }
      setActionSuccess(
        `Provider ${provider.providerId} ${
          updated.enabled ? 'enabled' : 'disabled'
        }.`,
      );
    });

  const saveCredential = (providerId: string) => {
    const value = credentials[providerId] ?? '';
    return runProviderAction(
      providerActionKeys.saveCredential(providerId),
      async () => {
        const status = await api.updateProviderCredential(providerId, value);
        if (!alive.current) {
          return;
        }
        updateCredentialRow(providerId, status);
        clearVerification(providerId);
        setActionSuccess(
          status.restartRequired
            ? `API key saved for ${providerId}. Restart the runtime before you verify this provider.`
            : `API key saved for ${providerId}. Use Verify to test the connection.`,
        );
      },
      {
        validate: () => {
          if (!value.trim()) {
            setActionError(
              messageError(`Enter an API key for ${providerId} to save.`),
            );
            setActionSuccess(null);
            return false;
          }
          return true;
        },
        onError: (cause) => {
          setActionError(credentialError(cause, [value, value.trim()]));
        },
        onFinally: () => {
          setCredentials((current) => ({ ...current, [providerId]: '' }));
        },
      },
    );
  };

  const removeCredential = (providerId: string) =>
    runProviderAction(
      providerActionKeys.removeCredential(providerId),
      async () => {
        const status = await api.updateProviderCredential(providerId, null);
        if (!alive.current) {
          return;
        }
        updateCredentialRow(providerId, status);
        clearVerification(providerId);
        setRemoveTarget(null);
        setActionSuccess(
          status.restartRequired
            ? `Managed API key removed for ${providerId}. Restart the runtime before you verify this provider.`
            : `Managed API key removed for ${providerId}.${
                status.apiKeySource === 'environment'
                  ? ' The environment credential is now in use.'
                  : ''
              } Use Verify to test the connection.`,
        );
      },
      {
        onError: (cause) => {
          setRemoveTarget(null);
          setActionError(credentialError(cause, []));
        },
      },
    );

  const requestRemoveCredential = (provider: ProviderSettings) => {
    setActionError(null);
    setActionSuccess(null);
    setRemoveTarget(provider);
  };

  const cancelRemoveCredential = () => {
    if (busyKey === null) {
      setRemoveTarget(null);
    }
  };

  const saveEndpoint = (providerId: string) => {
    const baseUrl = endpoints[providerId]?.trim() ?? '';
    return runProviderAction(
      providerActionKeys.saveEndpoint(providerId),
      async () => {
        const updated = await api.updateProvider(providerId, { baseUrl });
        if (!alive.current) {
          return;
        }
        updateProviderRow(updated);
        setEndpoints((current) => ({ ...current, [providerId]: '' }));
        setVerifications((current) => {
          const next = { ...current };
          delete next[providerId];
          return next;
        });
        setModelsByProvider((current) => {
          const next = { ...current };
          delete next[providerId];
          return next;
        });
        setModelErrors((current) => ({ ...current, [providerId]: null }));
        setActionSuccess(`Endpoint saved for ${providerId}.`);
      },
      {
        validate: () => {
          if (!baseUrl) {
            setActionError(messageError('Enter an endpoint URL to save.'));
            setActionSuccess(null);
            return false;
          }
          return true;
        },
      },
    );
  };

  const loadModels = (providerId: string) =>
    runProviderAction(
      providerActionKeys.models(providerId),
      async () => {
        setModelErrors((current) => ({ ...current, [providerId]: null }));
        const result = await api.listProviderModels(providerId);
        if (!alive.current) {
          return;
        }
        setModelsByProvider((current) => ({
          ...current,
          [providerId]: result.models,
        }));
      },
      {
        clearMessages: false,
        onError: (cause) => {
          setModelErrors((current) => ({
            ...current,
            [providerId]: errorState(cause, () => void loadModels(providerId)),
          }));
        },
      },
    );

  const changeModel = (
    providerId: string,
    modelId: string,
    action: 'load' | 'unload',
  ) =>
    runProviderAction(
      providerActionKeys.model(action, providerId, modelId),
      async () => {
        const updated =
          action === 'load'
            ? await api.loadProviderModel(providerId, modelId)
            : await api.unloadProviderModel(providerId, modelId);
        if (!alive.current) {
          return;
        }
        setModelsByProvider((current) => {
          const models = current[providerId];
          if (!models) {
            return current;
          }
          return {
            ...current,
            [providerId]: models.map((model) =>
              model.providerId === updated.providerId &&
              model.modelId === updated.modelId
                ? updated
                : model,
            ),
          };
        });
        setActionSuccess(
          `Model ${updated.modelId} is ${modelStateLabel(
            updated.state,
          ).toLowerCase()}.`,
        );
      },
    );

  const updateEndpoint = (providerId: string, value: string) => {
    setEndpoints((current) => ({ ...current, [providerId]: value }));
  };

  const updateCredential = (providerId: string, value: string) => {
    setCredentials((current) => ({ ...current, [providerId]: value }));
  };

  return {
    busyKey,
    actionError,
    actionSuccess,
    endpoints,
    credentials,
    removeTarget,
    verifications,
    modelsByProvider,
    modelErrors,
    updateEndpoint,
    updateCredential,
    requestRemoveCredential,
    cancelRemoveCredential,
    verify,
    toggle,
    saveCredential,
    removeCredential,
    saveEndpoint,
    loadModels,
    changeModel,
  };
}
