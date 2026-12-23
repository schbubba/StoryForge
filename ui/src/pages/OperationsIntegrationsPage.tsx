import { useState, type FormEvent } from 'react';
import {
  operationsApi,
  type IntegrationAction,
  type IntegrationConnection,
  type IntegrationEndpoint,
  type IntegrationException,
  type IntegrationGrant,
} from '../api/operationsApi';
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
import { useAsyncLoad } from '../lib/useAsyncLoad';
import { OperationsNav, formatDateTime } from './operations/shared';

function errorText(cause: unknown, fallback: string): string {
  return cause instanceof Error ? cause.message : fallback;
}

export function OperationsIntegrationsPage() {
  return (
    <SessionPermissionsBoundary>
      <OperationsIntegrationsContent />
    </SessionPermissionsBoundary>
  );
}

function OperationsIntegrationsContent() {
  const { can, permissions } = useSessionPermissions();
  const canManage = can('operations.integrations.manage');
  const load = () => operationsApi.integrations();
  const { data, error, busy, reload } = useAsyncLoad(load, canManage);

  const [notice, setNotice] = useState<string | null>(null);
  const [actionError, setActionError] = useState<string | null>(null);
  const [submitting, setSubmitting] = useState(false);

  const [connectionName, setConnectionName] = useState('');
  const [adapterKind, setAdapterKind] = useState('signed_webhook');
  const [secretReference, setSecretReference] = useState('');
  const [endpointUrl, setEndpointUrl] = useState('');

  const [grantConnectionId, setGrantConnectionId] = useState('');
  const [granteeType, setGranteeType] = useState('rule');
  const [granteeId, setGranteeId] = useState('');
  const [grantOperation, setGrantOperation] = useState('notification.deliver');

  const [endpointConnectionId, setEndpointConnectionId] = useState('');
  const [endpointName, setEndpointName] = useState('');
  const [mappingType, setMappingType] = useState('work_item.create');
  const [mappingPriority, setMappingPriority] = useState('normal');

  const [resolutionNotes, setResolutionNotes] = useState<Record<string, string>>({});

  if (!canManage) {
    return (
      <>
        <PageHeader title="Integrations" />
        <OperationsNav />
        <PermissionDenied>
          {permissionRequiredText(
            'Managing integrations',
            'operations.integrations.manage',
            permissions,
          ) ?? 'Integrations need the operations.integrations.manage permission.'}
        </PermissionDenied>
      </>
    );
  }

  const run = async (label: string, task: () => Promise<unknown>) => {
    setActionError(null);
    setNotice(null);
    setSubmitting(true);
    try {
      await task();
      setNotice(label);
      reload();
    } catch (cause) {
      setActionError(errorText(cause, 'The operation failed.'));
    } finally {
      setSubmitting(false);
    }
  };

  const submitConnection = (event: FormEvent) => {
    event.preventDefault();
    const config = endpointUrl.trim() ? { endpointUrl: endpointUrl.trim() } : undefined;
    void run('Connection saved.', async () => {
      await operationsApi.createIntegrationConnection({
        name: connectionName.trim(),
        adapterKind,
        secretReference: secretReference.trim(),
        status: 'active',
        config,
      });
      setConnectionName('');
      setSecretReference('');
      setEndpointUrl('');
    });
  };

  const submitGrant = (event: FormEvent) => {
    event.preventDefault();
    void run('Grant saved.', async () => {
      await operationsApi.createIntegrationGrant(grantConnectionId.trim(), {
        granteeType,
        granteeId: granteeId.trim(),
        operations: [grantOperation],
        status: 'active',
      });
      setGranteeId('');
    });
  };

  const submitEndpoint = (event: FormEvent) => {
    event.preventDefault();
    const mappingConfig =
      mappingType === 'work_item.create' ? { priority: mappingPriority } : undefined;
    void run('Endpoint saved.', async () => {
      await operationsApi.createIntegrationEndpoint({
        connectionId: endpointConnectionId.trim(),
        name: endpointName.trim(),
        mappingType,
        mappingConfig,
        status: 'active',
        maxBodyBytes: 16384,
        rateLimitPerMinute: 60,
        replayWindowSeconds: 300,
      });
      setEndpointName('');
    });
  };

  const toggleConnection = (connection: IntegrationConnection) =>
    void run('Connection updated.', () =>
      operationsApi.updateIntegrationConnection(connection.connectionId, {
        status: connection.status === 'active' ? 'disabled' : 'active',
      }));

  const toggleGrant = (grant: IntegrationGrant) =>
    void run('Grant updated.', () =>
      operationsApi.updateIntegrationGrant(grant.grantId, {
        status: grant.status === 'active' ? 'revoked' : 'active',
      }));

  const toggleEndpoint = (endpoint: IntegrationEndpoint) =>
    void run('Endpoint updated.', () =>
      operationsApi.updateIntegrationEndpoint(endpoint.endpointId, {
        status: endpoint.status === 'active' ? 'disabled' : 'active',
      }));

  const retryAction = (action: IntegrationAction) =>
    void run('Action queued for retry.', () =>
      operationsApi.retryIntegrationAction(action.actionId));

  const resolveException = (exception: IntegrationException) =>
    void run('Exception resolved.', () =>
      operationsApi.resolveIntegrationException(
        exception.exceptionId,
        resolutionNotes[exception.exceptionId] ?? '',
      ));

  return (
    <>
      <PageHeader
        title="Integrations"
        description="Connections, grants, inbound endpoints and action outbox."
      />
      <OperationsNav />
      <p className="small">
        Vault references only. Secret values are never shown, stored in operations.db or
        returned by the API. Unknown outcomes are never retried blindly.
      </p>
      {notice && <p role="status">{notice}</p>}
      {actionError && <ErrorNotice message={actionError} />}
      {busy && !data && <LoadingState label="Loading integrations…" />}
      {error && <ErrorNotice error={error} title="Could not load integrations" />}

      <section className="panel" aria-label="Integration connections">
        <h2>Connections</h2>
        <form onSubmit={submitConnection}>
          <input
            aria-label="Connection name"
            placeholder="Connection name"
            value={connectionName}
            onChange={(event) => setConnectionName(event.target.value)}
            required
          />
          <select
            aria-label="Adapter kind"
            value={adapterKind}
            onChange={(event) => setAdapterKind(event.target.value)}
          >
            <option value="signed_webhook">signed_webhook</option>
            <option value="webhook">webhook</option>
          </select>
          <input
            aria-label="Vault secret reference"
            placeholder="vault://integrations/name"
            value={secretReference}
            onChange={(event) => setSecretReference(event.target.value)}
            required
          />
          <input
            aria-label="Endpoint URL"
            placeholder="https://example.test/hook"
            value={endpointUrl}
            onChange={(event) => setEndpointUrl(event.target.value)}
          />
          <button type="submit" disabled={submitting}>
            Add connection
          </button>
        </form>
        {data?.connections.length ? (
          <ul>
            {data.connections.map((connection) => (
              <li key={connection.connectionId}>
                <strong>{connection.name}</strong> ({connection.adapterKind}, {connection.status}){' '}
                <code>{connection.secretReference}</code>{' '}
                <button type="button" onClick={() => toggleConnection(connection)}>
                  {connection.status === 'active' ? 'Disable' : 'Enable'}
                </button>
              </li>
            ))}
          </ul>
        ) : (
          <EmptyState>No connections</EmptyState>
        )}
      </section>

      <section className="panel" aria-label="Integration grants">
        <h2>Grants</h2>
        <form onSubmit={submitGrant}>
          <input
            aria-label="Grant connection"
            placeholder="Connection ID"
            value={grantConnectionId}
            onChange={(event) => setGrantConnectionId(event.target.value)}
            required
          />
          <select
            aria-label="Grantee type"
            value={granteeType}
            onChange={(event) => setGranteeType(event.target.value)}
          >
            <option value="rule">rule</option>
            <option value="endpoint">endpoint</option>
          </select>
          <input
            aria-label="Grantee ID"
            placeholder="Rule or endpoint ID"
            value={granteeId}
            onChange={(event) => setGranteeId(event.target.value)}
            required
          />
          <select
            aria-label="Grant operation"
            value={grantOperation}
            onChange={(event) => setGrantOperation(event.target.value)}
          >
            <option value="notification.deliver">notification.deliver</option>
            <option value="webhook.post">webhook.post</option>
            <option value="inbound.receive">inbound.receive</option>
          </select>
          <button type="submit" disabled={submitting}>
            Add grant
          </button>
        </form>
        {data?.grants.length ? (
          <ul>
            {data.grants.map((grant) => (
              <li key={grant.grantId}>
                {grant.granteeType} {grant.granteeId} on {grant.connectionId}:{' '}
                <code>{grant.operationsJson}</code> ({grant.status}){' '}
                <button type="button" onClick={() => toggleGrant(grant)}>
                  {grant.status === 'active' ? 'Revoke' : 'Activate'}
                </button>
              </li>
            ))}
          </ul>
        ) : (
          <EmptyState>No grants</EmptyState>
        )}
      </section>

      <section className="panel" aria-label="Inbound endpoints">
        <h2>Inbound endpoints</h2>
        <form onSubmit={submitEndpoint}>
          <input
            aria-label="Endpoint connection"
            placeholder="Connection ID"
            value={endpointConnectionId}
            onChange={(event) => setEndpointConnectionId(event.target.value)}
            required
          />
          <input
            aria-label="Endpoint name"
            placeholder="Endpoint name"
            value={endpointName}
            onChange={(event) => setEndpointName(event.target.value)}
            required
          />
          <select
            aria-label="Mapping type"
            value={mappingType}
            onChange={(event) => setMappingType(event.target.value)}
          >
            <option value="work_item.create">work_item.create</option>
            <option value="event.record">event.record</option>
          </select>
          {mappingType === 'work_item.create' && (
            <select
              aria-label="Mapping priority"
              value={mappingPriority}
              onChange={(event) => setMappingPriority(event.target.value)}
            >
              <option value="low">low</option>
              <option value="normal">normal</option>
              <option value="high">high</option>
              <option value="urgent">urgent</option>
            </select>
          )}
          <button type="submit" disabled={submitting}>
            Add endpoint
          </button>
        </form>
        {data?.endpoints.length ? (
          <ul>
            {data.endpoints.map((endpoint) => (
              <li key={endpoint.endpointId}>
                <strong>{endpoint.name}</strong> ({endpoint.mappingType}, {endpoint.status}){' '}
                <code>{endpoint.endpointId}</code> {endpoint.maxBodyBytes}B,{' '}
                {endpoint.rateLimitPerMinute}/min{' '}
                <button type="button" onClick={() => toggleEndpoint(endpoint)}>
                  {endpoint.status === 'active' ? 'Disable' : 'Enable'}
                </button>
              </li>
            ))}
          </ul>
        ) : (
          <EmptyState>No endpoints</EmptyState>
        )}
      </section>

      <section className="panel" aria-label="Action outbox">
        <h2>Actions</h2>
        {data?.actions.length ? (
          <table>
            <thead>
              <tr>
                <th>Action</th>
                <th>Operation</th>
                <th>Status</th>
                <th>Attempts</th>
                <th>External</th>
                <th>Created</th>
                <th />
              </tr>
            </thead>
            <tbody>
              {data.actions.map((action) => (
                <tr key={action.actionId}>
                  <td>
                    <code>{action.actionId}</code>
                  </td>
                  <td>{action.operation}</td>
                  <td>{action.status}</td>
                  <td>{action.attempts}</td>
                  <td>{action.externalId ?? '—'}</td>
                  <td>{formatDateTime(action.createdAt)}</td>
                  <td>
                    {action.status === 'failed' && (
                      <button type="button" onClick={() => retryAction(action)}>
                        Retry
                      </button>
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        ) : (
          <EmptyState>No actions</EmptyState>
        )}
      </section>

      <section className="panel" aria-label="Integration exceptions">
        <h2>Exceptions</h2>
        {data?.exceptions.length ? (
          <ul>
            {data.exceptions.map((exception) => (
              <li key={exception.exceptionId}>
                <strong>{exception.status}</strong> {exception.reasonCode}: {exception.detail} (work
                item <code>{exception.workItemId}</code>)
                {exception.status === 'open' ? (
                  <span>
                    {' '}
                    <input
                      aria-label={`Resolution note for ${exception.exceptionId}`}
                      placeholder="Resolution note"
                      value={resolutionNotes[exception.exceptionId] ?? ''}
                      onChange={(event) =>
                        setResolutionNotes((current) => ({
                          ...current,
                          [exception.exceptionId]: event.target.value,
                        }))
                      }
                    />
                    <button type="button" onClick={() => resolveException(exception)}>
                      Resolve
                    </button>
                  </span>
                ) : (
                  <span> — {exception.resolutionNote}</span>
                )}
              </li>
            ))}
          </ul>
        ) : (
          <EmptyState>No exceptions</EmptyState>
        )}
      </section>

      <section className="panel" aria-label="Inbound receipts">
        <h2>Recent inbound receipts</h2>
        {data?.receipts.length ? (
          <ul>
            {data.receipts.map((receipt) => (
              <li key={receipt.receiptId}>
                {receipt.status} {receipt.providerEventId ?? '—'} {receipt.reasonCode ?? ''} (
                {formatDateTime(receipt.receivedAt)})
              </li>
            ))}
          </ul>
        ) : (
          <EmptyState>No receipts</EmptyState>
        )}
      </section>
    </>
  );
}
