import { useState } from 'react';
import { operationsApi } from '../api/operationsApi';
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

export function DefinitionsPage() {
  return (
    <SessionPermissionsBoundary>
      <DefinitionsContent />
    </SessionPermissionsBoundary>
  );
}

function DefinitionsContent() {
  const { can, permissions } = useSessionPermissions();
  const canRead = can('operations.definitions.read');
  const canManage = can('operations.definitions.manage');
  const load = () =>
    Promise.all([
      operationsApi.operationTypes('published'),
      operationsApi.recordTypes('published'),
      operationsApi.definitionSamples(),
    ]).then(([operationTypes, recordTypes, samples]) => ({
      operationTypes: operationTypes.items,
      recordTypes: recordTypes.items,
      samples: samples.samples,
    }));
  const { data, error, busy, reload } = useAsyncLoad(load, canRead);
  const [importing, setImporting] = useState<string | null>(null);
  const [notice, setNotice] = useState<string | null>(null);
  const [importError, setImportError] = useState<string | null>(null);

  if (!canRead) {
    return (
      <>
        <PageHeader title="Definitions" />
        <PermissionDenied>
          {permissionRequiredText(
            'Viewing definitions',
            'operations.definitions.read',
            permissions,
          ) ?? 'Definitions need the operations.definitions.read permission.'}
        </PermissionDenied>
      </>
    );
  }

  const importSample = async (sampleKey: string, version: string) => {
    setImportError(null);
    setNotice(null);
    setImporting(`${sampleKey}@${version}`);
    try {
      const result = await operationsApi.importDefinitionSample(
        sampleKey,
        version,
      );
      setNotice(
        `Imported ${result.sampleKey} ${result.version}: ${result.operationTypes.length} operation type(s), ${result.recordTypes.length} record type(s).`,
      );
      reload();
    } catch (cause) {
      setImportError(
        cause instanceof Error ? cause.message : 'Could not import the sample.',
      );
    } finally {
      setImporting(null);
    }
  };

  return (
    <>
      <PageHeader
        title="Definitions"
        description="Published operation and record types. Definitions are managed through the API; this view is read-only."
      />
      <OperationsNav />
      {busy && !data && <LoadingState label="Loading definitions…" />}
      {error && (
        <ErrorNotice
          error={error}
          title="Could not load definitions"
          onRetry={reload}
        />
      )}
      {data && (
        <div className="operations-stack">
          {notice && (
            <div className="notice notice-success" role="status">
              <p>{notice}</p>
            </div>
          )}
          {importError && (
            <ErrorNotice message={importError} title="Could not import sample" />
          )}
          <section className="card" aria-labelledby="samples-heading">
            <h2 id="samples-heading">Sample definitions</h2>
            {data.samples.length === 0 ? (
              <EmptyState>No sample definitions are available.</EmptyState>
            ) : (
              <ul className="operations-list">
                {data.samples.map((sample) => (
                  <li key={`${sample.sampleKey}-${sample.version}`}>
                    <strong>{sample.title ?? sample.sampleKey}</strong>{' '}
                    <span className="muted small">
                      {sample.sampleKey} · {sample.version}
                    </span>{' '}
                    {canManage && (
                      <button
                        type="button"
                        disabled={importing !== null}
                        onClick={() =>
                          void importSample(sample.sampleKey, sample.version)
                        }
                      >
                        {importing === `${sample.sampleKey}@${sample.version}`
                          ? 'Importing…'
                          : `Import sample ${sample.sampleKey} ${sample.version}`}
                      </button>
                    )}
                  </li>
                ))}
              </ul>
            )}
            {!canManage && (
              <p className="muted small">
                Importing samples needs the operations.definitions.manage
                permission.
              </p>
            )}
          </section>

          <section className="card" aria-labelledby="operation-types-heading">
            <h2 id="operation-types-heading">Operation types</h2>
            {data.operationTypes.length === 0 ? (
              <EmptyState>No operation types are published yet.</EmptyState>
            ) : (
              <div className="table-wrap">
                <table className="table">
                  <thead>
                    <tr>
                      <th>Type key</th>
                      <th>Label</th>
                      <th>Version</th>
                      <th>State</th>
                      <th>Published</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.operationTypes.map((definition) => (
                      <tr key={`${definition.typeKey}-${definition.version}`}>
                        <td>{definition.typeKey}</td>
                        <td>{definition.label}</td>
                        <td>{definition.version}</td>
                        <td>
                          <span className="badge">{definition.state}</span>
                        </td>
                        <td>{formatDateTime(definition.publishedAt)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>

          <section className="card" aria-labelledby="record-types-heading">
            <h2 id="record-types-heading">Record types</h2>
            {data.recordTypes.length === 0 ? (
              <EmptyState>No record types are published yet.</EmptyState>
            ) : (
              <div className="table-wrap">
                <table className="table">
                  <thead>
                    <tr>
                      <th>Type key</th>
                      <th>Label</th>
                      <th>Version</th>
                      <th>State</th>
                      <th>Published</th>
                    </tr>
                  </thead>
                  <tbody>
                    {data.recordTypes.map((definition) => (
                      <tr key={`${definition.typeKey}-${definition.version}`}>
                        <td>{definition.typeKey}</td>
                        <td>{definition.label}</td>
                        <td>{definition.version}</td>
                        <td>
                          <span className="badge">{definition.state}</span>
                        </td>
                        <td>{formatDateTime(definition.publishedAt)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </section>
        </div>
      )}
    </>
  );
}
