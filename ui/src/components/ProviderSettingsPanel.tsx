import { useRef, useState } from 'react';
import {
  api,
  type ProviderCredentialStatus,
  type ProviderModel,
  type ProviderSettings,
  type ProviderVerification,
} from '../api/client';
import {
  adminPermissionText,
  modelStateLabel,
  safeEndpointLabel,
} from '../lib/hostOperations';
import { useAlive, useAsyncLoad } from '../lib/useAsyncLoad';
import { ConfirmDialog } from './ConfirmDialog';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  messageError,
  type ErrorState,
} from './Feedback';

function modelCanLoad(state: string) {
  return state !== 'loaded' && state !== 'loading' && state !== 'unloading';
}

function redactSecrets(message: string, secrets: string[]) {
  return secrets
    .filter((secret) => secret.length > 0)
    .sort((left, right) => right.length - left.length)
    .reduce((text, secret) => text.split(secret).join('[redacted]'), message);
}

function credentialError(cause: unknown, secrets: string[]) {
  const state = errorState(cause);
  return { ...state, message: redactSecrets(state.message, secrets) };
}

export function ProviderSettingsPanel({
  admin,
  scopes,
}: {
  admin: boolean;
  scopes: string[] | null;
}) {
  const { data, setData, error, busy } = useAsyncLoad(api.listProviders);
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

  const verify = async (providerId: string) => {
    if (busyRef.current || !alive.current) {
      return;
    }
    busyRef.current = true;
    setBusyKey(`verify:${providerId}`);
    setActionError(null);
    setActionSuccess(null);
    try {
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
    } catch (cause) {
      if (alive.current) {
        setActionError(errorState(cause));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setBusyKey(null);
      }
    }
  };

  const toggle = async (provider: ProviderSettings) => {
    if (busyRef.current || !alive.current) {
      return;
    }
    busyRef.current = true;
    setBusyKey(`toggle:${provider.providerId}`);
    setActionError(null);
    setActionSuccess(null);
    try {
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
    } catch (cause) {
      if (alive.current) {
        setActionError(errorState(cause));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setBusyKey(null);
      }
    }
  };

  const saveCredential = async (providerId: string) => {
    if (busyRef.current || !alive.current) {
      return;
    }
    const value = credentials[providerId] ?? '';
    if (!value.trim()) {
      setActionError(messageError(`Enter an API key for ${providerId} to save.`));
      setActionSuccess(null);
      return;
    }
    busyRef.current = true;
    setBusyKey(`credential-save:${providerId}`);
    setActionError(null);
    setActionSuccess(null);
    try {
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
    } catch (cause) {
      if (alive.current) {
        setActionError(credentialError(cause, [value, value.trim()]));
      }
    } finally {
      if (alive.current) {
        setCredentials((current) => ({ ...current, [providerId]: '' }));
      }
      busyRef.current = false;
      if (alive.current) {
        setBusyKey(null);
      }
    }
  };

  const removeCredential = async (providerId: string) => {
    if (busyRef.current || !alive.current) {
      return;
    }
    busyRef.current = true;
    setBusyKey(`credential-remove:${providerId}`);
    setActionError(null);
    setActionSuccess(null);
    try {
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
    } catch (cause) {
      if (alive.current) {
        setRemoveTarget(null);
        setActionError(credentialError(cause, []));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setBusyKey(null);
      }
    }
  };

  const requestRemoveCredential = (provider: ProviderSettings) => {
    setActionError(null);
    setActionSuccess(null);
    setRemoveTarget(provider);
  };

  const saveEndpoint = async (providerId: string) => {
    if (busyRef.current || !alive.current) {
      return;
    }
    const baseUrl = endpoints[providerId]?.trim() ?? '';
    if (!baseUrl) {
      setActionError(messageError('Enter an endpoint URL to save.'));
      setActionSuccess(null);
      return;
    }
    busyRef.current = true;
    setBusyKey(`endpoint:${providerId}`);
    setActionError(null);
    setActionSuccess(null);
    try {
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
    } catch (cause) {
      if (alive.current) {
        setActionError(errorState(cause));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setBusyKey(null);
      }
    }
  };

  const loadModels = async (providerId: string) => {
    if (busyRef.current || !alive.current) {
      return;
    }
    busyRef.current = true;
    setBusyKey(`models:${providerId}`);
    setModelErrors((current) => ({ ...current, [providerId]: null }));
    try {
      const result = await api.listProviderModels(providerId);
      if (!alive.current) {
        return;
      }
      setModelsByProvider((current) => ({
        ...current,
        [providerId]: result.models,
      }));
    } catch (cause) {
      if (alive.current) {
        setModelErrors((current) => ({
          ...current,
          [providerId]: errorState(cause, () => void loadModels(providerId)),
        }));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setBusyKey(null);
      }
    }
  };

  const changeModel = async (
    providerId: string,
    modelId: string,
    action: 'load' | 'unload',
  ) => {
    if (busyRef.current || !alive.current) {
      return;
    }
    busyRef.current = true;
    setBusyKey(`${action}:${providerId}:${modelId}`);
    setActionError(null);
    setActionSuccess(null);
    try {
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
    } catch (cause) {
      if (alive.current) {
        setActionError(errorState(cause));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setBusyKey(null);
      }
    }
  };

  const providers = data?.providers ?? [];

  return (
    <section className="card" aria-labelledby="providers-heading">
      <h2 id="providers-heading" tabIndex={-1}>
        Providers
      </h2>
      <p className="muted small">
        Provider settings come from the host API. The host never returns API
        keys or credentials.
      </p>
      {busy && data === null && <LoadingState label="Loading providers…" />}
      {error !== null && <ErrorNotice error={error} />}
      {!admin && (
        <p className="muted small">
          {adminPermissionText('Provider management', scopes)}
        </p>
      )}
      {actionError !== null && (
        <ErrorNotice title="Provider action failed" error={actionError} />
      )}
      {actionSuccess !== null && (
        <p className="notice notice-success" role="status">
          {actionSuccess}
        </p>
      )}
      {data !== null && providers.length === 0 && (
        <EmptyState>No providers are reported by the host.</EmptyState>
      )}
      {data !== null && providers.length > 0 && (
        <div className="provider-list">
          {providers.map((provider) => {
            const models = modelsByProvider[provider.providerId];
            const verification = verifications[provider.providerId];
            const modelError = modelErrors[provider.providerId] ?? null;
            const modelsBusy = busyKey === `models:${provider.providerId}`;
            return (
              <article
                key={provider.providerId}
                className="provider-card"
                aria-labelledby={`provider-${provider.providerId}-heading`}
              >
                <div className="provider-header">
                  <h3 id={`provider-${provider.providerId}-heading`}>
                    {provider.providerId}
                  </h3>
                  <div className="provider-badges">
                    <span
                      className={`badge ${
                        provider.enabled ? 'badge-succeeded' : 'badge-skipped'
                      }`}
                    >
                      {provider.enabled ? 'Enabled' : 'Disabled'}
                    </span>
                    <span
                      className={`badge ${
                        provider.verified ? 'badge-approved' : 'badge-skipped'
                      }`}
                    >
                      {provider.verified ? 'Verified' : 'Not verified'}
                    </span>
                    <span className="badge">
                      {provider.modelCount} model
                      {provider.modelCount === 1 ? '' : 's'}
                    </span>
                    <span
                      className={`badge ${
                        provider.apiKeySet
                          ? 'badge-succeeded'
                          : 'badge-skipped'
                      }`}
                    >
                      {provider.apiKeySet ? 'API key set' : 'API key not set'}
                    </span>
                    <span className="badge">
                      Source: {provider.apiKeySource}
                    </span>
                    {provider.restartRequired && (
                      <span className="badge badge-waiting_for_approval">
                        Restart pending
                      </span>
                    )}
                  </div>
                </div>
                {provider.warning && (
                  <p className="notice notice-warning" role="status">
                    {provider.warning}
                  </p>
                )}
                {provider.restartRequired && (
                  <p className="notice notice-warning" role="status">
                    Restart required. The credential change is not active until
                    the runtime restarts. Then use Verify.
                  </p>
                )}
                {!provider.enabled && (
                  <p className="muted small">
                    Enable this provider before inspecting or managing its
                    models.
                  </p>
                )}
                {admin && (
                  <>
                    <form
                      className="provider-endpoint-row"
                      onSubmit={(event) => {
                        event.preventDefault();
                        void saveCredential(provider.providerId);
                      }}
                    >
                      <label className="field">
                        <span>
                          New API key for {provider.providerId}
                        </span>
                        <input
                          type="password"
                          autoComplete="new-password"
                          spellCheck={false}
                          value={credentials[provider.providerId] ?? ''}
                          placeholder="Enter a new API key"
                          onChange={(event) =>
                            setCredentials((current) => ({
                              ...current,
                              [provider.providerId]: event.target.value,
                            }))
                          }
                        />
                      </label>
                      <div className="actions">
                        <BusyButton
                          type="submit"
                          aria-label={`Save API key for ${provider.providerId}`}
                          busy={
                            busyKey === `credential-save:${provider.providerId}`
                          }
                          busyLabel="Saving…"
                          disabled={busyKey !== null}
                        >
                          Save API key
                        </BusyButton>
                        <BusyButton
                          aria-label={`Remove API key for ${provider.providerId}`}
                          busy={
                            busyKey ===
                            `credential-remove:${provider.providerId}`
                          }
                          busyLabel="Removing…"
                          disabled={
                            busyKey !== null ||
                            provider.apiKeySource !== 'managed'
                          }
                          onClick={() => requestRemoveCredential(provider)}
                        >
                          Remove API key
                        </BusyButton>
                      </div>
                    </form>
                    <div className="provider-endpoint-row">
                      <label className="field">
                        <span>
                          Endpoint URL for {provider.providerId} (optional)
                        </span>
                        <input
                          type="url"
                          value={endpoints[provider.providerId] ?? ''}
                          placeholder="Use the saved endpoint"
                          onChange={(event) =>
                            setEndpoints((current) => ({
                              ...current,
                              [provider.providerId]: event.target.value,
                            }))
                          }
                        />
                      </label>
                      <div className="actions">
                        <BusyButton
                          aria-label={`Verify ${provider.providerId}`}
                          busy={busyKey === `verify:${provider.providerId}`}
                          busyLabel="Verifying…"
                          disabled={busyKey !== null}
                          onClick={() => void verify(provider.providerId)}
                        >
                          Verify
                        </BusyButton>
                        <BusyButton
                          aria-label={`Save endpoint for ${provider.providerId}`}
                          busy={busyKey === `endpoint:${provider.providerId}`}
                          busyLabel="Saving…"
                          disabled={busyKey !== null}
                          onClick={() => void saveEndpoint(provider.providerId)}
                        >
                          Save endpoint
                        </BusyButton>
                      </div>
                    </div>
                    <div className="actions">
                      <BusyButton
                        aria-label={`${
                          provider.enabled ? 'Disable' : 'Enable'
                        } ${provider.providerId}`}
                        busy={busyKey === `toggle:${provider.providerId}`}
                        busyLabel="Updating…"
                        disabled={busyKey !== null}
                        onClick={() => void toggle(provider)}
                      >
                        {provider.enabled ? 'Disable' : 'Enable'}
                      </BusyButton>
                    </div>
                  </>
                )}
                {verification && (
                  <p className="notice notice-success" role="status">
                    Verified {verification.providerId} at{' '}
                    <span className="mono">
                      {safeEndpointLabel(verification.baseUrl)}
                    </span>{' '}
                    with {verification.healthMethod}{' '}
                    {verification.healthPath}: status {verification.statusCode}{' '}
                    in {verification.latencyMs.toFixed(1)} ms.
                  </p>
                )}
                <div className="actions">
                  <BusyButton
                    aria-label={`Show models for ${provider.providerId}`}
                    busy={modelsBusy}
                    busyLabel="Loading models…"
                    disabled={
                      !provider.enabled || (busyKey !== null && !modelsBusy)
                    }
                    onClick={() => void loadModels(provider.providerId)}
                  >
                    {models === undefined ? 'Inspect models' : 'Reload models'}
                  </BusyButton>
                </div>
                {provider.enabled && modelError !== null && (
                  <ErrorNotice error={modelError} />
                )}
                {provider.enabled && models !== undefined && (
                  <>
                    {models.length === 0 ? (
                      <EmptyState>No models reported for this provider.</EmptyState>
                    ) : (
                      <ul className="provider-models">
                        {models.map((model) => {
                          const loadKey = `load:${provider.providerId}:${model.modelId}`;
                          const unloadKey = `unload:${provider.providerId}:${model.modelId}`;
                          return (
                            <li
                              key={`${model.providerId}:${model.modelId}`}
                              className="provider-model"
                            >
                              <div>
                                <strong className="mono">{model.modelId}</strong>{' '}
                                <span className="badge">
                                  {modelStateLabel(model.state)}
                                </span>
                                {model.capabilities.length > 0 && (
                                  <p className="muted small">
                                    Capabilities: {model.capabilities.join(', ')}
                                  </p>
                                )}
                              </div>
                              {admin && (
                                <div className="actions">
                                  {modelCanLoad(model.state) && (
                                    <BusyButton
                                      aria-label={`Load ${model.modelId}`}
                                      busy={busyKey === loadKey}
                                      busyLabel="Loading…"
                                      disabled={busyKey !== null}
                                      onClick={() =>
                                        void changeModel(
                                          provider.providerId,
                                          model.modelId,
                                          'load',
                                        )
                                      }
                                    >
                                      Load
                                    </BusyButton>
                                  )}
                                  {model.state === 'loaded' && (
                                    <BusyButton
                                      aria-label={`Unload ${model.modelId}`}
                                      busy={busyKey === unloadKey}
                                      busyLabel="Unloading…"
                                      disabled={busyKey !== null}
                                      onClick={() =>
                                        void changeModel(
                                          provider.providerId,
                                          model.modelId,
                                          'unload',
                                        )
                                      }
                                    >
                                      Unload
                                    </BusyButton>
                                  )}
                                </div>
                              )}
                            </li>
                          );
                        })}
                      </ul>
                    )}
                  </>
                )}
              </article>
            );
          })}
        </div>
      )}
      <ConfirmDialog
        open={removeTarget !== null}
        title="Remove managed API key"
        confirmLabel="Remove API key"
        busyLabel="Removing…"
        danger
        busy={
          removeTarget !== null &&
          busyKey === `credential-remove:${removeTarget.providerId}`
        }
        onCancel={() => {
          if (busyKey === null) {
            setRemoveTarget(null);
          }
        }}
        onConfirm={() => {
          if (removeTarget) {
            void removeCredential(removeTarget.providerId);
          }
        }}
      >
        {removeTarget && (
          <p>
            Remove the managed API key for{' '}
            <strong>{removeTarget.providerId}</strong>?{' '}
            {removeTarget.warning
              ? 'An environment credential is also present. It will become active after you remove the managed key.'
              : 'If an environment credential is also present, it will become active after you remove the managed key.'}{' '}
            Use Verify after the change.
          </p>
        )}
      </ConfirmDialog>
    </section>
  );
}
