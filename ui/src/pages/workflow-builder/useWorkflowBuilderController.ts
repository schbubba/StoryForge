import { useRef, useState } from 'react';
import { useSearchParams } from 'react-router-dom';
import { executionOrder, topLevelDiagnostics } from '../../lib/workflowBuilder';
import { createBuilderDraftActions } from './useBuilderDraftActions';
import {
  createStartDraftTest,
  useBuilderTestRunState,
} from './useBuilderTestRun';
import { useBuilderVersions } from './useBuilderVersions';
import { useBuilderWorkspace } from './useBuilderWorkspace';
import type { Notice } from './types';

export function useWorkflowBuilderController(canWrite: boolean) {
  const [search] = useSearchParams();
  const alive = useRef(true);
  const [notice, setNotice] = useState<Notice | null>(null);
  const initialDraftId = search.get('draft');
  const initialCopy = search.get('copy');

  const versions = useBuilderVersions(alive, setNotice);
  const testRun = useBuilderTestRunState();
  const workspace = useBuilderWorkspace({
    alive,
    initialDraftId,
    initialCopy,
    setNotice,
    setProjectId: testRun.setProjectId,
    setTestInputs: testRun.setTestInputs,
    setTestErrors: testRun.setTestErrors,
    setTestRun: testRun.setTestRun,
    setVersionDetail: versions.setVersionDetail,
    loadVersions: versions.loadVersions,
  });

  const startDraftTest = createStartDraftTest({
    alive,
    canWrite,
    draft: workspace.draft,
    projectId: testRun.projectId,
    testInputs: testRun.testInputs,
    persistDraft: workspace.persistDraft,
    setTestErrors: testRun.setTestErrors,
    setTestRun: testRun.setTestRun,
    setValidation: workspace.setValidation,
    setError: workspace.setError,
    setNotice,
    setPending: workspace.setPending,
  });

  const draftActions = createBuilderDraftActions({
    alive,
    canWrite,
    draft: workspace.draft,
    templateId: workspace.templateId,
    copyKey: workspace.copyKey,
    importFile: workspace.importFile,
    importInputRef: workspace.importInputRef,
    persistDraft: workspace.persistDraft,
    reloadDrafts: workspace.reloadDrafts,
    loadVersions: versions.loadVersions,
    setDraft: workspace.setDraft,
    rememberEtag: workspace.rememberEtag,
    markSaved: workspace.markSaved,
    setDrafts: workspace.setDrafts,
    setValidation: workspace.setValidation,
    setError: workspace.setError,
    setNotice,
    setPending: workspace.setPending,
    setConfirmDelete: workspace.setConfirmDelete,
    setImportFile: workspace.setImportFile,
    setVersions: versions.setVersions,
    setVersionDetail: versions.setVersionDetail,
    setTestInputs: testRun.setTestInputs,
    setTestErrors: testRun.setTestErrors,
    setTestRun: testRun.setTestRun,
  });

  const busy = workspace.pending !== null;
  const disabled = !canWrite || busy;
  const diagnostics = workspace.validation?.diagnostics ?? [];
  const order = workspace.draft
    ? executionOrder(workspace.draft.steps)
    : { items: [], cycleIds: [] };
  const topDiagnostics = topLevelDiagnostics(diagnostics);
  const selectedTemplate = workspace.templates.find(
    (item) => item.id === workspace.templateId,
  );
  const draft = workspace.draft;
  const contracts = workspace.contracts;
  const hasUnknownCapability =
    draft !== null &&
    contracts !== null &&
    draft.requiredCapabilities.some(
      (capability) =>
        !contracts.capabilities.some(
          (known) => `${known.id}@${known.version}` === capability,
        ),
    );

  return {
    ...versions,
    ...testRun,
    ...workspace,
    ...draftActions,
    notice,
    startDraftTest,
    busy,
    disabled,
    diagnostics,
    order,
    topDiagnostics,
    selectedTemplate,
    hasUnknownCapability,
  };
}
