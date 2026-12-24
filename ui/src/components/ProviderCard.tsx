import type {
  ProviderModel,
  ProviderSettings,
  ProviderVerification,
} from '../api/client';
import { modelStateLabel, safeEndpointLabel } from '../lib/hostOperations';
import { providerActionKeys } from '../lib/providerActionKeys';
import { BusyButton, EmptyState, ErrorNotice, type ErrorState } from './Feedback';

function modelCanLoad(state: string) {
  return state !== 'loaded' && state !== 'loading' && state !== 'unloading';
}

function accessibleLabel(
  busy: boolean,
  busyLabel: string,
  idleLabel: string,
): string {
  return busy ? busyLabel : idleLabel;
}

interface ProviderCardProps {
  provider: ProviderSettings;
  admin: boolean;
  models: ProviderModel[] | undefined;
  verification: ProviderVerification | undefined;
  modelError: ErrorState | null;
  busyKey: string | null;
  credential: string;
  endpoint: string;
  onCredentialChange: (value: string) => void;
  onEndpointChange: (value: string) => void;
  onSaveCredential: () => void;
  onRequestRemoveCredential: () => void;
  onVerify: () => void;
  onSaveEndpoint: () => void;
  onToggle: () => void;
  onLoadModels: () => void;
  onChangeModel: (modelId: string, action: 'load' | 'unload') => void;
}

export function ProviderCard({
  provider,
  admin,
  models,
  verification,
  modelError,
  busyKey,
  credential,
  endpoint,
  onCredentialChange,
  onEndpointChange,
  onSaveCredential,
  onRequestRemoveCredential,
  onVerify,
  onSaveEndpoint,
  onToggle,
  onLoadModels,
  onChangeModel,
}: ProviderCardProps) {
  const modelsBusy = busyKey === providerActionKeys.models(provider.providerId);
  const saveCredentialBusy =
    busyKey === providerActionKeys.saveCredential(provider.providerId);
  const removeCredentialBusy =
    busyKey === providerActionKeys.removeCredential(provider.providerId);
  const verifyBusy = busyKey === providerActionKeys.verify(provider.providerId);
  const saveEndpointBusy =
    busyKey === providerActionKeys.saveEndpoint(provider.providerId);
  const toggleBusy = busyKey === providerActionKeys.toggle(provider.providerId);

  return (
    <article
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
              provider.apiKeySet ? 'badge-succeeded' : 'badge-skipped'
            }`}
          >
            {provider.apiKeySet ? 'API key set' : 'API key not set'}
          </span>
          <span className="badge">Source: {provider.apiKeySource}</span>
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
          Restart required. The credential change is not active until the
          runtime restarts. Then use Verify.
        </p>
      )}
      {!provider.enabled && (
        <p className="muted small">
          Enable this provider before inspecting or managing its models.
        </p>
      )}
      {admin && (
        <>
          <form
            className="provider-endpoint-row"
            onSubmit={(event) => {
              event.preventDefault();
              onSaveCredential();
            }}
          >
            <label className="field">
              <span>New API key for {provider.providerId}</span>
              <input
                type="password"
                autoComplete="new-password"
                spellCheck={false}
                value={credential}
                placeholder="Enter a new API key"
                onChange={(event) => onCredentialChange(event.target.value)}
              />
            </label>
            <div className="actions">
              <BusyButton
                type="submit"
                aria-label={accessibleLabel(
                  saveCredentialBusy,
                  `Saving… API key for ${provider.providerId}`,
                  `Save API key for ${provider.providerId}`,
                )}
                busy={saveCredentialBusy}
                busyLabel="Saving…"
                disabled={busyKey !== null}
              >
                Save API key
              </BusyButton>
              <BusyButton
                aria-label={accessibleLabel(
                  removeCredentialBusy,
                  `Removing… API key for ${provider.providerId}`,
                  `Remove API key for ${provider.providerId}`,
                )}
                busy={removeCredentialBusy}
                busyLabel="Removing…"
                disabled={
                  busyKey !== null || provider.apiKeySource !== 'managed'
                }
                onClick={onRequestRemoveCredential}
              >
                Remove API key
              </BusyButton>
            </div>
          </form>
          <div className="provider-endpoint-row">
            <label className="field">
              <span>Endpoint URL for {provider.providerId} (optional)</span>
              <input
                type="url"
                value={endpoint}
                placeholder="Use the saved endpoint"
                onChange={(event) => onEndpointChange(event.target.value)}
              />
            </label>
            <div className="actions">
              <BusyButton
                aria-label={accessibleLabel(
                  verifyBusy,
                  `Verifying… ${provider.providerId}`,
                  `Verify ${provider.providerId}`,
                )}
                busy={verifyBusy}
                busyLabel="Verifying…"
                disabled={busyKey !== null}
                onClick={onVerify}
              >
                Verify
              </BusyButton>
              <BusyButton
                aria-label={accessibleLabel(
                  saveEndpointBusy,
                  `Saving… endpoint for ${provider.providerId}`,
                  `Save endpoint for ${provider.providerId}`,
                )}
                busy={saveEndpointBusy}
                busyLabel="Saving…"
                disabled={busyKey !== null}
                onClick={onSaveEndpoint}
              >
                Save endpoint
              </BusyButton>
            </div>
          </div>
          <div className="actions">
            <BusyButton
              aria-label={accessibleLabel(
                toggleBusy,
                `Updating… ${provider.providerId}`,
                `${provider.enabled ? 'Disable' : 'Enable'} ${
                  provider.providerId
                }`,
              )}
              busy={toggleBusy}
              busyLabel="Updating…"
              disabled={busyKey !== null}
              onClick={onToggle}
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
          with {verification.healthMethod} {verification.healthPath}: status{' '}
          {verification.statusCode} in {verification.latencyMs.toFixed(1)} ms.
        </p>
      )}
      <div className="actions">
        <BusyButton
          aria-label={accessibleLabel(
            modelsBusy,
            `Loading models… for ${provider.providerId}`,
            `${models === undefined ? 'Inspect' : 'Reload'} models for ${
              provider.providerId
            }`,
          )}
          busy={modelsBusy}
          busyLabel="Loading models…"
          disabled={!provider.enabled || (busyKey !== null && !modelsBusy)}
          onClick={onLoadModels}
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
                const loadKey = providerActionKeys.model(
                  'load',
                  provider.providerId,
                  model.modelId,
                );
                const unloadKey = providerActionKeys.model(
                  'unload',
                  provider.providerId,
                  model.modelId,
                );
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
                            aria-label={accessibleLabel(
                              busyKey === loadKey,
                              `Loading… ${model.modelId}`,
                              `Load ${model.modelId}`,
                            )}
                            busy={busyKey === loadKey}
                            busyLabel="Loading…"
                            disabled={busyKey !== null}
                            onClick={() => onChangeModel(model.modelId, 'load')}
                          >
                            Load
                          </BusyButton>
                        )}
                        {model.state === 'loaded' && (
                          <BusyButton
                            aria-label={accessibleLabel(
                              busyKey === unloadKey,
                              `Unloading… ${model.modelId}`,
                              `Unload ${model.modelId}`,
                            )}
                            busy={busyKey === unloadKey}
                            busyLabel="Unloading…"
                            disabled={busyKey !== null}
                            onClick={() =>
                              onChangeModel(model.modelId, 'unload')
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
}
