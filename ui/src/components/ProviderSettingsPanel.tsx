import { api } from '../api/client';
import { adminPermissionText } from '../lib/hostOperations';
import { providerActionKeys } from '../lib/providerActionKeys';
import { useSessionPermissions } from '../lib/sessionPermissions';
import { useAsyncLoad } from '../lib/useAsyncLoad';
import { useProviderActions } from '../lib/useProviderActions';
import { ConfirmDialog } from './ConfirmDialog';
import { EmptyState, ErrorNotice, LoadingState } from './Feedback';
import { ProviderCard } from './ProviderCard';

export function ProviderSettingsPanel() {
  const { scopes, permissions, can } = useSessionPermissions();
  const canRead = can('installation.read', 'read');
  const admin = can('installation.manage', 'admin');
  const { data, setData, error, busy } = useAsyncLoad(
    api.listProviders,
    canRead,
  );
  const {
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
  } = useProviderActions({ setData });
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
      {!canRead ? (
        <p className="muted small">
          {adminPermissionText(
            'Provider management',
            scopes,
            'installation.manage',
            permissions,
          )}
        </p>
      ) : (
        <>
          {busy && data === null && <LoadingState label="Loading providers…" />}
          {error !== null && <ErrorNotice error={error} />}
          {!admin && (
            <p className="muted small">
              {adminPermissionText(
                'Provider management',
                scopes,
                'installation.manage',
                permissions,
              )}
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
              {providers.map((provider) => (
                <ProviderCard
                  key={provider.providerId}
                  provider={provider}
                  admin={admin}
                  models={modelsByProvider[provider.providerId]}
                  verification={verifications[provider.providerId]}
                  modelError={modelErrors[provider.providerId] ?? null}
                  busyKey={busyKey}
                  credential={credentials[provider.providerId] ?? ''}
                  endpoint={endpoints[provider.providerId] ?? ''}
                  onCredentialChange={(value) =>
                    updateCredential(provider.providerId, value)
                  }
                  onEndpointChange={(value) =>
                    updateEndpoint(provider.providerId, value)
                  }
                  onSaveCredential={() =>
                    void saveCredential(provider.providerId)
                  }
                  onRequestRemoveCredential={() =>
                    requestRemoveCredential(provider)
                  }
                  onVerify={() => void verify(provider.providerId)}
                  onSaveEndpoint={() => void saveEndpoint(provider.providerId)}
                  onToggle={() => void toggle(provider)}
                  onLoadModels={() => void loadModels(provider.providerId)}
                  onChangeModel={(modelId, action) =>
                    void changeModel(provider.providerId, modelId, action)
                  }
                />
              ))}
            </div>
          )}
        </>
      )}
      <ConfirmDialog
        open={removeTarget !== null}
        title="Remove managed API key"
        confirmLabel="Remove API key"
        busyLabel="Removing…"
        danger
        busy={
          removeTarget !== null &&
          busyKey === providerActionKeys.removeCredential(removeTarget.providerId)
        }
        onCancel={cancelRemoveCredential}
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
