import type { Dispatch, RefObject, SetStateAction } from 'react';
import type { WorkflowSummary } from '../../api/client';
import type {
  BuilderDraft,
  BuilderDraftSummary,
  BuilderTemplate,
} from '../../api/workflowBuilderApi';
import { BusyButton, EmptyState } from '../../components/Feedback';
import { workflowScopeLabel } from '../../components/WorkflowPackageScopeLabel';

interface BuilderSidebarProps {
  canWrite: boolean;
  busy: boolean;
  disabled: boolean;
  pending: string | null;
  templates: BuilderTemplate[];
  templateId: string;
  setTemplateId: Dispatch<SetStateAction<string>>;
  copyKey: string;
  setCopyKey: Dispatch<SetStateAction<string>>;
  packages: WorkflowSummary[];
  selectedTemplate: BuilderTemplate | undefined;
  createDraft: () => Promise<void>;
  importInputRef: RefObject<HTMLInputElement | null>;
  importFile: File | null;
  setImportFile: Dispatch<SetStateAction<File | null>>;
  importDraft: () => Promise<void>;
  drafts: BuilderDraftSummary[];
  draft: BuilderDraft | null;
  openDraft: (draftId: string) => Promise<void>;
  reloadDrafts: () => Promise<void>;
}

export function BuilderSidebar({
  canWrite,
  busy,
  disabled,
  pending,
  templates,
  templateId,
  setTemplateId,
  copyKey,
  setCopyKey,
  packages,
  selectedTemplate,
  createDraft,
  importInputRef,
  importFile,
  setImportFile,
  importDraft,
  drafts,
  draft,
  openDraft,
  reloadDrafts,
}: BuilderSidebarProps) {
  return (
    <aside className="builder-sidebar">
      <section className="builder-card">
        <h2>New workflow draft</h2>
        {canWrite ? (
          <>
            <label className="field" htmlFor="builder-template">
              <span>Starter template</span>
              <select
                id="builder-template"
                disabled={busy || Boolean(copyKey)}
                value={templateId}
                onChange={(event) => setTemplateId(event.target.value)}
              >
                {templates.map((template) => (
                  <option key={template.id} value={template.id}>
                    {template.name}
                  </option>
                ))}
              </select>
              {selectedTemplate && !copyKey && (
                <span className="muted small">
                  {selectedTemplate.description}
                </span>
              )}
            </label>
            <label className="field" htmlFor="builder-copy">
              <span>Or copy a published package</span>
              <select
                id="builder-copy"
                disabled={busy}
                value={copyKey}
                onChange={(event) => setCopyKey(event.target.value)}
              >
                <option value="">Do not copy a package</option>
                {packages.map((item) => {
                  const key = `${item.id}@${item.version}`;
                  return (
                    <option key={key} value={key}>
                      {`${item.id}@${item.version} — ${item.name} (${workflowScopeLabel(item.scope)})`}
                    </option>
                  );
                })}
                {copyKey &&
                  !packages.some(
                    (item) => `${item.id}@${item.version}` === copyKey,
                  ) && (
                    <option value={copyKey}>
                      {copyKey} (unavailable)
                    </option>
                  )}
              </select>
              <span className="muted small">
                Copying creates an editable draft for this organization.
                Publishing makes it available to this organization only.
                Published packages stay unchanged.
              </span>
            </label>
            <div className="actions">
              <BusyButton
                className="primary"
                busy={busy}
                busyLabel={pending ?? 'Working…'}
                disabled={busy || (!copyKey && !templateId)}
                onClick={() => void createDraft()}
              >
                Create draft
              </BusyButton>
            </div>
          </>
        ) : (
          <p className="muted small">
            Creating a draft needs the workflow.write permission.
          </p>
        )}
      </section>

      <section className="builder-card">
        <h2>Import package</h2>
        <label className="field" htmlFor="builder-import">
          <span>Workflow package zip archive</span>
          <input
            id="builder-import"
            ref={importInputRef}
            type="file"
            accept=".zip,application/zip"
            disabled={disabled}
            onChange={(event) =>
              setImportFile(event.target.files?.[0] ?? null)
            }
          />
        </label>
        <p className="muted small">
          Imports a package zip as a draft in this organization.
          Publishing makes it available to this organization only.
          Supported files inside the archive are YAML, Markdown, JSON and
          text files within the archive limits.
        </p>
        <div className="actions">
          <BusyButton
            busy={busy}
            busyLabel={pending ?? 'Working…'}
            disabled={disabled || !importFile}
            onClick={() => void importDraft()}
          >
            Import as draft
          </BusyButton>
        </div>
      </section>

      <section className="builder-card">
        <div className="builder-card-head">
          <h2>Saved drafts</h2>
          <button
            type="button"
            disabled={busy}
            onClick={() => void reloadDrafts()}
          >
            Refresh
          </button>
        </div>
        <p className="muted small">
          Drafts belong to the active organization.
        </p>
        {drafts.length === 0 ? (
          <EmptyState>No saved drafts yet.</EmptyState>
        ) : (
          <ul className="builder-draft-list">
            {drafts.map((item) => (
              <li key={item.draftId}>
                <button
                  type="button"
                  className={`builder-draft-button ${
                    draft?.draftId === item.draftId ? 'selected' : ''
                  }`}
                  disabled={busy}
                  aria-current={
                    draft?.draftId === item.draftId ? 'true' : undefined
                  }
                  onClick={() => void openDraft(item.draftId)}
                >
                  <strong>{item.name || item.id || item.draftId}</strong>
                  <span className="muted small">
                    {item.id || '(no id)'}@{item.version || '(no version)'}
                  </span>
                  {item.publishedVersions.length > 0 && (
                    <span className="muted small">
                      Published:{' '}
                      {item.publishedVersions
                        .map((version) => `v${version}`)
                        .join(', ')}
                    </span>
                  )}
                </button>
              </li>
            ))}
          </ul>
        )}
      </section>
    </aside>
  );
}
