import { Link } from 'react-router-dom';
import type { WorkflowDetail, WorkflowSummary } from '../../api/client';
import type { BuilderDraft } from '../../api/workflowBuilderApi';
import { ErrorNotice, LoadingState, type ErrorState } from '../../components/Feedback';
import { WorkflowPackageScopeLabel } from '../../components/WorkflowPackageScopeLabel';

interface BuilderPublishedVersionsProps {
  draft: BuilderDraft;
  versions: WorkflowSummary[];
  versionsId?: string;
  versionsLoading: boolean;
  versionError: ErrorState | null;
  versionDetail: WorkflowDetail | null;
  versionBusy: string | null;
  loadVersions: (id: string) => Promise<void>;
  viewVersion: (summary: WorkflowSummary) => Promise<void>;
  exportVersion: (summary: WorkflowSummary) => Promise<void>;
}

export function BuilderPublishedVersions({
  draft,
  versions,
  versionsId = '',
  versionsLoading,
  versionError,
  versionDetail,
  versionBusy,
  loadVersions,
  viewVersion,
  exportVersion,
}: BuilderPublishedVersionsProps) {
  return (
    <section className="builder-card" aria-label="Published versions">
      <div className="builder-card-head">
        <h3>Published versions</h3>
        <div className="actions">
          <button
            type="button"
            disabled={versionsLoading || !draft.id.trim()}
            onClick={() => void loadVersions(draft.id)}
          >
            Refresh versions
          </button>
        </div>
      </div>
      <p className="muted small">
        Published versions visible to this organization are immutable
        package directories. Existing projects and runs keep their
        package snapshots. New runs in this organization can select
        any published version in the{' '}
        <Link to="/">workflow catalog</Link>.
      </p>
      {versionsId &&
        versions.length > 0 &&
        draft.id.trim() !== versionsId && (
          <div className="notice notice-warning" role="status">
            <p>
              Published versions below are for <code>{versionsId}</code>.
              Select Refresh versions to load versions for{' '}
              <code>{draft.id || '(no id)'}</code>.
            </p>
          </div>
        )}
      {versionsLoading && (
        <LoadingState label="Loading published versions…" />
      )}
      {versionError !== null && <ErrorNotice error={versionError} />}
      {!versionsLoading && versionError === null && versions.length === 0 && (
        <p className="muted small">
          No published versions for{' '}
          <code>{draft.id || '(no id)'}</code> yet. Publish this
          draft to create the first version.
        </p>
      )}
      {versions.length > 0 && (
        <ul className="builder-version-list">
          {versions.map((summary) => {
            const key = `${summary.id}@${summary.version}`;
            const selected =
              versionDetail?.id === summary.id &&
              versionDetail?.version === summary.version;
            return (
              <li key={key} className="builder-version-item">
                <div className="builder-card-head">
                  <button
                    type="button"
                    className={`approval-select ${
                      selected ? 'selected' : ''
                    }`}
                    disabled={versionBusy !== null}
                    aria-pressed={selected}
                    onClick={() => void viewVersion(summary)}
                  >
                    <strong>
                      {summary.id}@{summary.version} — {summary.name}
                    </strong>
                    <span className="muted small">
                      {summary.description}
                    </span>
                    <span className="package-scope-row">
                      <WorkflowPackageScopeLabel scope={summary.scope} />
                    </span>
                    <span className="muted small">
                      Package path: {summary.path}
                    </span>
                  </button>
                  <div className="actions">
                    <button
                      type="button"
                      disabled={versionBusy !== null}
                      onClick={() => void viewVersion(summary)}
                    >
                      View version
                    </button>
                    <button
                      type="button"
                      disabled={versionBusy !== null}
                      onClick={() => void exportVersion(summary)}
                    >
                      Export version
                    </button>
                    <Link
                      to={`/runs?workflow=${encodeURIComponent(key)}`}
                    >
                      Runs for this version
                    </Link>
                  </div>
                </div>
                {selected && versionDetail && (
                  <div className="builder-version-detail">
                    <p>{versionDetail.description}</p>
                    <dl className="facts">
                      <div>
                        <dt>Scope</dt>
                        <dd>
                          <WorkflowPackageScopeLabel
                            scope={versionDetail.scope}
                          />
                        </dd>
                      </div>
                      <div>
                        <dt>Package path</dt>
                        <dd>
                          <code>{versionDetail.path}</code>
                        </dd>
                      </div>
                      <div>
                        <dt>Schema</dt>
                        <dd>{versionDetail.schema}</dd>
                      </div>
                      <div>
                        <dt>Runtime contract</dt>
                        <dd>{versionDetail.runtimeContract}</dd>
                      </div>
                      <div>
                        <dt>Capabilities</dt>
                        <dd>
                          {versionDetail.requiredCapabilities.join(
                            ', ',
                          ) || 'None'}
                        </dd>
                      </div>
                    </dl>
                    <h4>Inputs and outputs</h4>
                    <ul className="builder-order-outputs">
                      {versionDetail.inputs.map((input) => (
                        <li key={`input-${input.name}`}>
                          Input <code>{input.name}</code> · model{' '}
                          <code>{input.model}</code>
                          {input.required ? ' · required' : ''}
                        </li>
                      ))}
                      {versionDetail.outputs.map((output) => (
                        <li key={`output-${output.name}`}>
                          Output <code>{output.name}</code> ←{' '}
                          <code>{output.from}</code> · model{' '}
                          <code>{output.model}</code>
                        </li>
                      ))}
                    </ul>
                    <h4>Steps</h4>
                    <ol className="builder-order-outputs">
                      {versionDetail.steps.map((step) => (
                        <li key={step.id}>
                          <code>{step.id}</code> · {step.type}@
                          {step.version}
                          {step.dependsOn.length > 0
                            ? ` · after ${step.dependsOn.join(', ')}`
                            : ''}
                          {step.when
                            ? ` · when ${step.when}`
                            : ''}
                        </li>
                      ))}
                    </ol>
                  </div>
                )}
              </li>
            );
          })}
        </ul>
      )}
    </section>
  );
}
