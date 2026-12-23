import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { ConfirmDialog } from '../components/ConfirmDialog';
import {
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import { BuilderCapabilitiesCard } from './workflow-builder/BuilderCapabilitiesCard';
import { BuilderDraftTestSection } from './workflow-builder/BuilderDraftTestSection';
import { BuilderInputsSection } from './workflow-builder/BuilderInputsSection';
import { BuilderModelsSection } from './workflow-builder/BuilderModelsSection';
import { BuilderOutputsSection } from './workflow-builder/BuilderOutputsSection';
import { BuilderOverview } from './workflow-builder/BuilderOverview';
import { BuilderProfileCard } from './workflow-builder/BuilderProfileCard';
import { BuilderPublishedVersions } from './workflow-builder/BuilderPublishedVersions';
import { BuilderPublishLifecycle } from './workflow-builder/BuilderPublishLifecycle';
import { BuilderSidebar } from './workflow-builder/BuilderSidebar';
import { BuilderStepsSection } from './workflow-builder/BuilderStepsSection';
import { BuilderStructurePreview } from './workflow-builder/BuilderStructurePreview';
import { useWorkflowBuilderController } from './workflow-builder/useWorkflowBuilderController';

export function WorkflowBuilderPage() {
  return (
    <SessionPermissionsBoundary>
      <WorkflowBuilderPageContent />
    </SessionPermissionsBoundary>
  );
}

function WorkflowBuilderPageContent() {
  const { can, scopes, permissions } = useSessionPermissions();
  const permissionsKnown = scopes !== null || permissions !== null;
  const canRead = !permissionsKnown || can('workflow.read', 'read');
  const canWrite = !permissionsKnown || can('workflow.write', 'admin');
  const canRun = !permissionsKnown || can('workflow.execute', 'run');
  const {
    templates,
    drafts,
    packages,
    contracts,
    projects,
    draft,
    validation,
    versions,
    versionsId,
    versionsLoading,
    versionDetail,
    versionBusy,
    versionError,
    templateId,
    copyKey,
    importFile,
    loading,
    loadError,
    error,
    notice,
    pending,
    confirmDelete,
    hasUnsavedChanges,
    projectId,
    testInputs,
    testErrors,
    testRun,
    busy,
    disabled,
    diagnostics,
    order,
    topDiagnostics,
    selectedTemplate,
    hasUnknownCapability,
    importInputRef,
    setTemplateId,
    setCopyKey,
    setImportFile,
    setProjectId,
    setTestInputs,
    setTestErrors,
    setConfirmDelete,
    applyDraft,
    openDraft,
    reloadDrafts,
    saveDraft,
    validateDraft,
    publishDraft,
    exportDraft,
    createDraft,
    importDraft,
    deleteDraft,
    startDraftTest,
    loadVersions,
    viewVersion,
    exportVersion,
  } = useWorkflowBuilderController(canWrite);
  const [pendingReplacement, setPendingReplacement] = useState<{
    label: string;
    action: () => Promise<void>;
  } | null>(null);

  useEffect(() => {
    if (!hasUnsavedChanges) {
      return undefined;
    }
    const warn = (event: BeforeUnloadEvent) => {
      event.preventDefault();
      event.returnValue = '';
    };
    window.addEventListener('beforeunload', warn);
    return () => window.removeEventListener('beforeunload', warn);
  }, [hasUnsavedChanges]);

  const guardReplacement = (
    action: () => Promise<void>,
    label: string,
  ): Promise<void> => {
    if (!hasUnsavedChanges) {
      return action();
    }
    setPendingReplacement({ label, action });
    return Promise.resolve();
  };

  if (permissionsKnown && !canRead) {
    return (
      <section className="page">
        <PageHeader
          title="Workflow builder"
          description="Create and publish workflow packages."
        />
        <PermissionDenied>
          You need the workflow.read permission to use the workflow builder.
        </PermissionDenied>
      </section>
    );
  }

  return (
    <section className="page">
      <PageHeader
        title="Workflow builder"
        description="Create, validate, version and publish workflow packages for the active organization without editing YAML."
        actions={
          <>
            <Link to="/">Workflow catalog</Link>
            <Link to="/runs">Recent runs</Link>
          </>
        }
      />

      {loadError !== null && <ErrorNotice error={loadError} />}
      {!canWrite && permissionsKnown && (
        <div className="notice notice-warning" role="status">
          <strong className="notice-title">Read-only session</strong>
          <p>
            You can browse, validate and export saved drafts and published
            versions. Changing or publishing a workflow needs the
            workflow.write permission.
          </p>
        </div>
      )}
      {error !== null && <ErrorNotice error={error} />}
      {notice !== null && (
        <div
          className={`notice ${
            notice.tone === 'success'
              ? 'notice-success'
              : notice.tone === 'warning'
                ? 'notice-warning'
                : ''
          }`}
          role="status"
        >
          <p>{notice.text}</p>
          {testRun && notice.runId === undefined && testRun.runId && (
            <p>
              <Link to={`/runs/${encodeURIComponent(testRun.runId)}`}>
                Open draft test run {testRun.runId}
              </Link>
            </p>
          )}
        </div>
      )}

      {loading && drafts.length === 0 && draft === null ? (
        <LoadingState label="Loading workflow builder…" />
      ) : (
        <div className="builder-layout">
          <BuilderSidebar
            canWrite={canWrite}
            busy={busy}
            disabled={disabled}
            pending={pending}
            templates={templates}
            templateId={templateId}
            setTemplateId={setTemplateId}
            copyKey={copyKey}
            setCopyKey={setCopyKey}
            packages={packages}
            selectedTemplate={selectedTemplate}
            createDraft={() =>
              guardReplacement(createDraft, 'creating another draft')
            }
            importInputRef={importInputRef}
            importFile={importFile}
            setImportFile={setImportFile}
            importDraft={() =>
              guardReplacement(importDraft, 'importing a package as a draft')
            }
            drafts={drafts}
            draft={draft}
            openDraft={(draftId) =>
              guardReplacement(() => openDraft(draftId), 'opening another draft')
            }
            reloadDrafts={reloadDrafts}
          />

          <div className="builder-main">
            {draft === null ? (
              loading ? (
                <LoadingState label="Loading drafts…" />
              ) : (
                <EmptyState>
                  Create a draft, import a package archive, or select a saved
                  draft to start authoring.
                </EmptyState>
              )
            ) : (
              <>
                <BuilderOverview
                  draft={draft}
                  validation={validation}
                  diagnostics={diagnostics}
                  topDiagnostics={topDiagnostics}
                  pending={pending}
                  busy={busy}
                  disabled={disabled}
                  canWrite={canWrite}
                  hasUnsavedChanges={hasUnsavedChanges}
                  saveDraft={saveDraft}
                  validateDraft={validateDraft}
                  publishDraft={publishDraft}
                  exportDraft={exportDraft}
                  setConfirmDelete={setConfirmDelete}
                />

                <BuilderProfileCard
                  draft={draft}
                  disabled={disabled}
                  applyDraft={applyDraft}
                />

                <BuilderCapabilitiesCard
                  draft={draft}
                  contracts={contracts}
                  disabled={disabled}
                  applyDraft={applyDraft}
                  hasUnknownCapability={hasUnknownCapability}
                />

                <BuilderModelsSection
                  draft={draft}
                  diagnostics={diagnostics}
                  disabled={disabled}
                  applyDraft={applyDraft}
                />

                <BuilderInputsSection
                  draft={draft}
                  disabled={disabled}
                  applyDraft={applyDraft}
                />

                <BuilderOutputsSection
                  draft={draft}
                  disabled={disabled}
                  applyDraft={applyDraft}
                />

                <BuilderStepsSection
                  draft={draft}
                  contracts={contracts}
                  diagnostics={diagnostics}
                  disabled={disabled}
                  applyDraft={applyDraft}
                />

                <BuilderStructurePreview draft={draft} order={order} />

                <BuilderDraftTestSection
                  draft={draft}
                  canRun={canRun}
                  busy={busy}
                  pending={pending}
                  projectId={projectId}
                  setProjectId={setProjectId}
                  projects={projects}
                  testInputs={testInputs}
                  setTestInputs={setTestInputs}
                  testErrors={testErrors}
                  setTestErrors={setTestErrors}
                  testRun={testRun}
                  startDraftTest={startDraftTest}
                />

                <BuilderPublishedVersions
                  draft={draft}
                  versions={versions}
                  versionsId={versionsId}
                  versionsLoading={versionsLoading}
                  versionError={versionError}
                  versionDetail={versionDetail}
                  versionBusy={versionBusy}
                  loadVersions={loadVersions}
                  viewVersion={viewVersion}
                  exportVersion={exportVersion}
                />

                <BuilderPublishLifecycle canWrite={canWrite} />

                <ConfirmDialog
                  open={pendingReplacement !== null}
                  title="Discard unsaved changes?"
                  confirmLabel="Discard and continue"
                  danger
                  onCancel={() => setPendingReplacement(null)}
                  onConfirm={() => {
                    const replacement = pendingReplacement;
                    setPendingReplacement(null);
                    if (replacement) {
                      void replacement.action();
                    }
                  }}
                >
                  <p>
                    You have unsaved changes in{' '}
                    <code>{draft.name || draft.id || draft.draftId}</code>. If
                    you continue with {pendingReplacement?.label} without
                    saving, these edits cannot be recovered.
                  </p>
                </ConfirmDialog>

                <ConfirmDialog
                  open={confirmDelete}
                  title="Delete draft?"
                  confirmLabel="Delete draft"
                  danger
                  busy={pending === 'Deleting draft…'}
                  onCancel={() => setConfirmDelete(false)}
                  onConfirm={() => void deleteDraft()}
                >
                  <p>
                    This deletes draft{' '}
                    <code>{draft.name || draft.id || draft.draftId}</code>. It
                    does not delete any published workflow version.
                  </p>
                </ConfirmDialog>
              </>
            )}
          </div>
        </div>
      )}
    </section>
  );
}
