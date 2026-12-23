import type { Dispatch, SetStateAction } from 'react';
import type {
  BuilderDiagnostic,
  BuilderDraft,
  BuilderValidationResponse,
} from '../../api/workflowBuilderApi';
import { BusyButton } from '../../components/Feedback';
import { BuilderDiagnostics } from '../../components/WorkflowBuilderControls';

interface BuilderOverviewProps {
  draft: BuilderDraft;
  validation: BuilderValidationResponse | null;
  diagnostics: BuilderDiagnostic[];
  topDiagnostics: BuilderDiagnostic[];
  pending: string | null;
  busy: boolean;
  disabled: boolean;
  canWrite: boolean;
  hasUnsavedChanges?: boolean;
  saveDraft: () => Promise<void>;
  validateDraft: () => Promise<void>;
  publishDraft: () => Promise<void>;
  exportDraft: () => Promise<void>;
  setConfirmDelete: Dispatch<SetStateAction<boolean>>;
}

export function BuilderOverview({
  draft,
  validation,
  diagnostics,
  topDiagnostics,
  pending,
  busy,
  disabled,
  canWrite,
  hasUnsavedChanges = false,
  saveDraft,
  validateDraft,
  publishDraft,
  exportDraft,
  setConfirmDelete,
}: BuilderOverviewProps) {
  return (
    <section className="builder-card builder-overview">
      <div className="builder-card-head">
        <div>
          <h2>{draft.name || draft.id || 'Untitled workflow'}</h2>
          <p className="muted small">
            Draft {draft.draftId} ·{' '}
            {draft.id || '(no id)'}@{draft.version || '(no version)'}
            {draft.publishedVersions.length > 0
              ? ` · published: ${draft.publishedVersions
                  .map((version) => `v${version}`)
                  .join(', ')}`
              : ''}
          </p>
        </div>
        <div className="actions">
          <BusyButton
            busy={pending === 'Saving…'}
            busyLabel="Saving…"
            disabled={disabled}
            onClick={() => void saveDraft()}
          >
            Save draft
          </BusyButton>
          <BusyButton
            busy={pending === 'Validating…'}
            busyLabel="Validating…"
            disabled={busy}
            onClick={() => void validateDraft()}
          >
            Validate
          </BusyButton>
          <BusyButton
            className="primary"
            busy={pending === 'Publishing…'}
            busyLabel="Publishing…"
            disabled={disabled}
            onClick={() => void publishDraft()}
          >
            Publish version
          </BusyButton>
          <button
            type="button"
            disabled={busy}
            onClick={() => void exportDraft()}
          >
            Export zip
          </button>
          {canWrite && (
            <button
              type="button"
              className="danger"
              disabled={disabled}
              onClick={() => setConfirmDelete(true)}
            >
              Delete draft
            </button>
          )}
        </div>
      </div>
      {hasUnsavedChanges && (
        <p className="notice notice-warning" role="status">
          Unsaved changes. Select Save draft to keep them before you switch
          drafts.
        </p>
      )}
      <div className="builder-validation" aria-live="polite">
        {validation === null ? (
          <p className="muted small">
            This draft is not validated yet. Select Validate to check
            the whole workflow before publishing.
          </p>
        ) : (
          <div
            className={`notice ${
              validation.valid
                ? 'notice-success'
                : ''
            }`}
            role={validation.valid ? 'status' : 'alert'}
          >
            <strong className="notice-title">
              {validation.valid
                ? 'Validation passed'
                : 'Validation failed'}
            </strong>
            {topDiagnostics.length > 0 && (
              <BuilderDiagnostics diagnostics={topDiagnostics} />
            )}
            {diagnostics.length > 0 &&
              topDiagnostics.length === 0 && (
                <p className="small">
                  Diagnostics are shown on the model and step cards
                  below, and in this list:
                </p>
              )}
            {diagnostics.length > 0 && (
              <details>
                <summary>
                  All diagnostics ({diagnostics.length})
                </summary>
                <BuilderDiagnostics diagnostics={diagnostics} />
              </details>
            )}
            {validation.valid && diagnostics.length === 0 && (
              <p className="small">
                The draft can be published. Publish it to create a
                new immutable version.
              </p>
            )}
          </div>
        )}
      </div>
    </section>
  );
}
