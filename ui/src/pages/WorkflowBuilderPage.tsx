import { useEffect, useRef, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import {
  api,
  ApiError,
  type ProjectSummary,
  type WorkflowDetail,
  type WorkflowSummary,
} from '../api/client';
import {
  workflowBuilderApi,
  type BuilderDraft,
  type BuilderDraftSummary,
  type BuilderTemplate,
  type BuilderValidationResponse,
} from '../api/workflowBuilderApi';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  type ErrorState,
} from '../components/Feedback';
import { ConfirmDialog } from '../components/ConfirmDialog';
import { PageHeader } from '../components/PageHeader';
import { BuilderDiagnostics, KeyValueEditor } from '../components/WorkflowBuilderControls';
import {
  WorkflowPackageScopeLabel,
  workflowScopeLabel,
} from '../components/WorkflowPackageScopeLabel';
import { WorkflowBuilderModelEditor } from '../components/WorkflowBuilderModelEditor';
import { WorkflowBuilderStepEditor } from '../components/WorkflowBuilderStepEditor';
import { workflowErrorState } from '../lib/workflowErrors';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import {
  apiDiagnosticsToBuilder,
  buildTestInputs,
  capabilityDeclarations,
  downloadExport,
  draftContent,
  executionOrder,
  fileToBase64,
  findModel,
  initialTestInputText,
  modelForKind,
  modelPathForId,
  skeletonForModel,
  testRequest,
  topLevelDiagnostics,
  uniqueId,
  withCapabilities,
  type WorkflowContracts,
  type WorkflowModel,
  type WorkflowStep,
} from '../lib/workflowBuilder';

export function WorkflowBuilderPage() {
  return (
    <SessionPermissionsBoundary>
      <WorkflowBuilderPageContent />
    </SessionPermissionsBoundary>
  );
}

interface Notice {
  tone: 'success' | 'warning' | 'info';
  text: string;
  runId?: string;
}

function summaryOf(draft: BuilderDraft): BuilderDraftSummary {
  return {
    draftId: draft.draftId,
    id: draft.id,
    name: draft.name,
    version: draft.version,
    description: draft.description,
    createdAt: draft.createdAt,
    updatedAt: draft.updatedAt,
    publishedVersions: draft.publishedVersions,
  };
}

function addModel(draft: BuilderDraft): BuilderDraft {
  const id = uniqueId(
    'model',
    draft.models.map((model) => model.id),
  );
  const path = modelPathForId(id);
  const model: WorkflowModel = {
    id,
    name: 'New model',
    version: '1.0.0',
    kind: 'object',
    description: 'Describe this data model.',
    path,
    fields: [
      {
        name: 'value',
        type: 'string',
        required: true,
        description: '',
        model: null,
        items: null,
        constraints: {},
      },
    ],
  };
  return { ...draft, models: [...draft.models, model] };
}

function addStep(
  draft: BuilderDraft,
  contracts: WorkflowContracts | null,
): BuilderDraft | null {
  if (!contracts || contracts.stepTypes.length === 0) {
    return null;
  }
  const type =
    contracts.stepTypes.find((candidate) => candidate.id === 'text.generate') ??
    contracts.stepTypes[0];
  const id = uniqueId(
    'step',
    draft.steps.map((step) => step.id),
  );
  const step: WorkflowStep = {
    id,
    type: type.id,
    version: type.version,
    description: type.purpose,
    metadata: {},
    configuration: {},
    inputs: type.inputs
      .filter((port) => port.required)
      .map((port) => ({
        name: port.name,
        model: modelForKind(draft.models, port.kind),
        from: null,
      })),
    outputs: type.outputs
      .filter((port) => port.required)
      .map((port) => ({
        name: port.name,
        model: modelForKind(draft.models, port.kind),
      })),
    dependsOn: draft.steps.length > 0 ? [draft.steps[draft.steps.length - 1].id] : [],
    when: null,
    serviceKind: null,
    operation: null,
  };
  return {
    ...draft,
    requiredCapabilities: withCapabilities(
      draft.requiredCapabilities,
      capabilityDeclarations(type, contracts),
    ),
    steps: [...draft.steps, step],
  };
}

function removeStep(draft: BuilderDraft, stepIndex: number): BuilderDraft {
  const removed = draft.steps[stepIndex];
  const removedId = removed.id;
  if (!removedId) {
    return { ...draft, steps: draft.steps.filter((_, index) => index !== stepIndex) };
  }
  return {
    ...draft,
    outputs: draft.outputs.filter(
      (output) =>
        output.from !== removedId && !output.from.startsWith(`${removedId}.`),
    ),
    steps: draft.steps
      .filter((_, index) => index !== stepIndex)
      .map((step) => ({
        ...step,
        dependsOn: step.dependsOn.filter(
          (dependency) => dependency !== removedId,
        ),
        inputs: step.inputs.map((input) =>
          input.from &&
          (input.from === removedId || input.from.startsWith(`${removedId}.`))
            ? { ...input, from: null }
            : input,
        ),
        when:
          step.when &&
          (step.when === removedId || step.when.startsWith(`${removedId}.`))
            ? null
            : step.when,
      })),
  };
}

function moveItem<T>(items: readonly T[], from: number, to: number): T[] {
  if (to < 0 || to >= items.length) {
    return [...items];
  }
  const next = [...items];
  const [item] = next.splice(from, 1);
  next.splice(to, 0, item);
  return next;
}

function WorkflowBuilderPageContent() {
  const [search] = useSearchParams();
  const { can, scopes, permissions } = useSessionPermissions();
  const permissionsKnown = scopes !== null || permissions !== null;
  const canRead = !permissionsKnown || can('workflow.read', 'read');
  const canWrite = !permissionsKnown || can('workflow.write', 'admin');
  const canRun = !permissionsKnown || can('workflow.execute', 'run');

  const [templates, setTemplates] = useState<BuilderTemplate[]>([]);
  const [drafts, setDrafts] = useState<BuilderDraftSummary[]>([]);
  const [packages, setPackages] = useState<WorkflowSummary[]>([]);
  const [contracts, setContracts] = useState<WorkflowContracts | null>(null);
  const [projects, setProjects] = useState<ProjectSummary[]>([]);
  const [draft, setDraft] = useState<BuilderDraft | null>(null);
  const [validation, setValidation] =
    useState<BuilderValidationResponse | null>(null);
  const [versions, setVersions] = useState<WorkflowSummary[]>([]);
  const [versionsLoading, setVersionsLoading] = useState(false);
  const [versionDetail, setVersionDetail] = useState<WorkflowDetail | null>(
    null,
  );
  const [versionBusy, setVersionBusy] = useState<string | null>(null);
  const [versionError, setVersionError] = useState<ErrorState | null>(null);

  const [templateId, setTemplateId] = useState('text-generation');
  const [copyKey, setCopyKey] = useState('');
  const [importFile, setImportFile] = useState<File | null>(null);

  const [loading, setLoading] = useState(true);
  const [loadError, setLoadError] = useState<ErrorState | null>(null);
  const [error, setError] = useState<ErrorState | null>(null);
  const [notice, setNotice] = useState<Notice | null>(null);
  const [pending, setPending] = useState<string | null>(null);
  const [confirmDelete, setConfirmDelete] = useState(false);

  const [projectId, setProjectId] = useState('');
  const [testInputs, setTestInputs] = useState<Record<string, string>>({});
  const [testErrors, setTestErrors] = useState<Record<string, string>>({});
  const [testRun, setTestRun] = useState<{
    runId: string;
    status: string;
  } | null>(null);

  const alive = useRef(true);
  const importInputRef = useRef<HTMLInputElement>(null);
  const initialDraftId = search.get('draft');
  const initialCopy = search.get('copy');

  useEffect(() => {
    alive.current = true;
    void loadInitial();
    return () => {
      alive.current = false;
    };
    // Initial load runs once for the page mount.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const loadInitial = async () => {
    setLoading(true);
    setLoadError(null);
    try {
      const [
        templateList,
        draftList,
        workflowList,
        contractResponse,
        projectList,
      ] = await Promise.all([
        workflowBuilderApi.listTemplates(),
        workflowBuilderApi.listDrafts(),
        api.listWorkflows(),
        api.getWorkflowContracts(),
        api.listProjects(false, 200),
      ]);
      if (!alive.current) {
        return;
      }
      setTemplates(templateList);
      setDrafts(draftList);
      setPackages(workflowList.packages);
      setContracts(contractResponse);
      setProjects(projectList);
      setProjectId((current) =>
        current || projectList[0]?.projectId || '',
      );
      if (templateList[0] && !templateList.some((item) => item.id === templateId)) {
        setTemplateId(templateList[0].id);
      }
      if (initialCopy) {
        const matching = workflowList.packages.find(
          (item) => `${item.id}@${item.version}` === initialCopy,
        );
        if (matching) {
          setCopyKey(initialCopy);
        }
      }
      if (initialDraftId) {
        try {
          const loaded = await workflowBuilderApi.getDraft(initialDraftId);
          if (alive.current) {
            setDraft(loaded);
            setTestInputs(initialTestInputText(loaded));
            setValidation(null);
            void loadVersions(loaded.id);
          }
        } catch (cause) {
          if (alive.current) {
            setError(workflowErrorState(cause, undefined, 'draft'));
          }
        }
      }
    } catch (cause) {
      if (alive.current) {
        setLoadError(workflowErrorState(cause, () => void loadInitial()));
      }
    } finally {
      if (alive.current) {
        setLoading(false);
      }
    }
  };

  const reloadDrafts = async () => {
    try {
      const list = await workflowBuilderApi.listDrafts();
      if (alive.current) {
        setDrafts(list);
      }
    } catch {
      // The current action already reported its result; keep the old list.
    }
  };

  const loadVersions = async (id: string) => {
    if (!id.trim()) {
      setVersions([]);
      return;
    }
    setVersionsLoading(true);
    setVersionError(null);
    try {
      const list = await workflowBuilderApi.listVersions(id.trim());
      if (alive.current) {
        setVersions(list);
      }
    } catch (cause) {
      if (alive.current) {
        setVersions([]);
        setVersionError(
          workflowErrorState(cause, () => void loadVersions(id.trim())),
        );
      }
    } finally {
      if (alive.current) {
        setVersionsLoading(false);
      }
    }
  };

  const openDraft = async (draftId: string) => {
    if (pending !== null) {
      return;
    }
    setPending('Opening draft…');
    setError(null);
    setNotice(null);
    setVersionDetail(null);
    setTestRun(null);
    setTestErrors({});
    try {
      const loaded = await workflowBuilderApi.getDraft(draftId);
      if (!alive.current) {
        return;
      }
      setDraft(loaded);
      setValidation(null);
      setTestInputs(initialTestInputText(loaded));
      void loadVersions(loaded.id);
    } catch (cause) {
      if (alive.current) {
        setError(
          workflowErrorState(cause, () => void openDraft(draftId), 'draft'),
        );
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  const applyDraft = (next: BuilderDraft) => {
    setDraft(next);
    setValidation(null);
    setError(null);
    setNotice(null);
  };

  const persistDraft = async (
    draftToSave: BuilderDraft,
  ): Promise<BuilderDraft | null> => {
    try {
      const saved = await workflowBuilderApi.updateDraft(
        draftToSave.draftId,
        draftContent(draftToSave),
      );
      if (!alive.current) {
        return saved;
      }
      setDraft(saved);
      setDrafts((current) => {
        const summary = summaryOf(saved);
        const exists = current.some((item) => item.draftId === saved.draftId);
        return exists
          ? current.map((item) =>
              item.draftId === saved.draftId ? summary : item,
            )
          : [summary, ...current];
      });
      return saved;
    } catch (cause) {
      if (alive.current) {
        setError(workflowErrorState(cause, undefined, 'draft'));
      }
      return null;
    }
  };

  const saveDraft = async () => {
    if (!draft || !canWrite) {
      return;
    }
    setPending('Saving…');
    setError(null);
    try {
      const saved = await persistDraft(draft);
      if (saved && alive.current) {
        setNotice({ tone: 'success', text: 'Draft saved.' });
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  const validateDraft = async () => {
    if (!draft) {
      return;
    }
    setPending(canWrite ? 'Saving…' : 'Validating…');
    setError(null);
    setNotice(null);
    try {
      const saved = canWrite ? await persistDraft(draft) : draft;
      if (!saved) {
        return;
      }
      setPending('Validating…');
      const result = await workflowBuilderApi.validateDraft(saved.draftId);
      if (!alive.current) {
        return;
      }
      setValidation(result);
      if (result.valid) {
        const warnings = result.diagnostics.filter(
          (item) => item.severity === 'warning',
        ).length;
        setNotice({
          tone: warnings > 0 ? 'warning' : 'success',
          text:
            warnings > 0
              ? `Validation passed with ${warnings} warning${warnings === 1 ? '' : 's'}. The draft can be published.`
              : 'Validation passed. The draft can be published.',
        });
      }
    } catch (cause) {
      if (alive.current) {
        setError(
          workflowErrorState(cause, () => void validateDraft(), 'draft'),
        );
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  const publishDraft = async () => {
    if (!draft) {
      return;
    }
    setPending('Saving…');
    setError(null);
    setNotice(null);
    try {
      const saved = await persistDraft(draft);
      if (!saved) {
        return;
      }
      setPending('Publishing…');
      const published = await workflowBuilderApi.publishDraft(saved.draftId);
      if (!alive.current) {
        return;
      }
      const publishedVersions = [
        ...new Set([...saved.publishedVersions, published.version]),
      ];
      const updated: BuilderDraft = { ...saved, publishedVersions };
      setDraft(updated);
      setDrafts((current) =>
        current.map((item) =>
          item.draftId === saved.draftId
            ? { ...item, publishedVersions }
            : item,
        ),
      );
      setNotice({
        tone: 'success',
        text: `Published ${published.id}@${published.version} for this organization. Earlier published versions stay unchanged.`,
      });
      await loadVersions(published.id);
      await reloadDrafts();
    } catch (cause) {
      if (alive.current) {
        if (cause instanceof ApiError && cause.diagnostics.length > 0) {
          try {
            const result = await workflowBuilderApi.validateDraft(
              draft.draftId,
            );
            if (alive.current) {
              setValidation(result);
            }
          } catch {
            if (alive.current) {
              setValidation({
                valid: false,
                diagnostics: apiDiagnosticsToBuilder(cause.diagnostics),
              });
            }
          }
        }
        setError(workflowErrorState(cause, undefined, 'draft'));
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  const createDraft = async () => {
    setPending('Creating draft…');
    setError(null);
    setNotice(null);
    setVersionDetail(null);
    try {
      let created: BuilderDraft;
      if (copyKey) {
        const separator = copyKey.lastIndexOf('@');
        created = await workflowBuilderApi.createDraft({
          copyFromId: copyKey.slice(0, separator),
          copyFromVersion: copyKey.slice(separator + 1),
        });
      } else {
        created = await workflowBuilderApi.createDraft({ template: templateId });
      }
      if (!alive.current) {
        return;
      }
      setDraft(created);
      setValidation(null);
      setTestInputs(initialTestInputText(created));
      setTestRun(null);
      setTestErrors({});
      setVersions([]);
      await reloadDrafts();
      void loadVersions(created.id);
      setNotice({
        tone: 'success',
        text: 'New draft created for this organization. It is stored outside published workflow packages until you publish.',
      });
    } catch (cause) {
      if (alive.current) {
        setError(workflowErrorState(cause, () => void createDraft()));
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  const importDraft = async () => {
    if (!importFile) {
      return;
    }
    setPending('Importing package…');
    setError(null);
    setNotice(null);
    try {
      const contentBase64 = await fileToBase64(importFile);
      const imported = await workflowBuilderApi.importDraft({
        fileName: importFile.name,
        contentBase64,
      });
      if (!alive.current) {
        return;
      }
      setDraft(imported);
      setValidation(null);
      setTestInputs(initialTestInputText(imported));
      setTestRun(null);
      setTestErrors({});
      setImportFile(null);
      if (importInputRef.current) {
        importInputRef.current.value = '';
      }
      await reloadDrafts();
      void loadVersions(imported.id);
      setNotice({
        tone: 'success',
        text: `Imported ${importFile.name} as a draft for this organization. Review it and validate before you publish.`,
      });
    } catch (cause) {
      if (alive.current) {
        setError(workflowErrorState(cause, () => void importDraft(), 'draft'));
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  const exportDraft = async () => {
    if (!draft) {
      return;
    }
    setPending('Preparing export…');
    setError(null);
    try {
      const saved = canWrite ? await persistDraft(draft) : draft;
      if (!saved) {
        return;
      }
      const exported = await workflowBuilderApi.exportDraft(saved.draftId);
      if (!alive.current) {
        return;
      }
      downloadExport(exported);
      setNotice({
        tone: 'success',
        text: `Exported ${exported.fileName}. The archive contains canonical workflow files.`,
      });
    } catch (cause) {
      if (alive.current) {
        setError(workflowErrorState(cause, () => void exportDraft(), 'draft'));
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  const exportVersion = async (summary: WorkflowSummary) => {
    setVersionBusy(`export-${summary.id}@${summary.version}`);
    setVersionError(null);
    try {
      const exported = await workflowBuilderApi.exportPublished(
        summary.id,
        summary.version,
      );
      if (!alive.current) {
        return;
      }
      downloadExport(exported);
      setNotice({
        tone: 'success',
        text: `Exported published version ${summary.id}@${summary.version} as ${exported.fileName}.`,
      });
    } catch (cause) {
      if (alive.current) {
        setVersionError(workflowErrorState(cause));
      }
    } finally {
      if (alive.current) {
        setVersionBusy(null);
      }
    }
  };

  const viewVersion = async (summary: WorkflowSummary) => {
    setVersionBusy(`view-${summary.id}@${summary.version}`);
    setVersionError(null);
    try {
      const detail = await api.getWorkflow(summary.id, summary.version);
      if (alive.current) {
        setVersionDetail(detail);
      }
    } catch (cause) {
      if (alive.current) {
        setVersionError(workflowErrorState(cause));
      }
    } finally {
      if (alive.current) {
        setVersionBusy(null);
      }
    }
  };

  const deleteDraft = async () => {
    if (!draft) {
      return;
    }
    setPending('Deleting draft…');
    setError(null);
    try {
      await workflowBuilderApi.deleteDraft(draft.draftId);
      if (!alive.current) {
        return;
      }
      setConfirmDelete(false);
      setDraft(null);
      setValidation(null);
      setVersions([]);
      setVersionDetail(null);
      setNotice({
        tone: 'success',
        text: 'Draft deleted. Published workflow versions are unchanged.',
      });
      await reloadDrafts();
    } catch (cause) {
      if (alive.current) {
        setConfirmDelete(false);
        setError(workflowErrorState(cause, undefined, 'draft'));
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  const startDraftTest = async () => {
    if (!draft) {
      return;
    }
    setError(null);
    setNotice(null);
    setTestErrors({});
    setTestRun(null);
    if (!projectId) {
      setError({
        message: 'Select a project before you start a draft test run.',
        requestId: null,
      });
      return;
    }
    const built = buildTestInputs(draft, testInputs);
    if (Object.keys(built.errors).length > 0) {
      setTestErrors(built.errors);
      return;
    }
    setPending(canWrite ? 'Saving…' : 'Starting draft test run…');
    try {
      const saved = canWrite ? await persistDraft(draft) : draft;
      if (!saved) {
        return;
      }
      setPending('Starting draft test run…');
      const response = await workflowBuilderApi.testDraft(
        saved.draftId,
        testRequest(projectId, built.inputs ?? {}),
      );
      if (!alive.current) {
        return;
      }
      setTestRun(response);
      setNotice({
        tone: 'success',
        text: `Draft test run started for ${saved.version} with a draft test version.`,
      });
    } catch (cause) {
      if (alive.current) {
        if (cause instanceof ApiError && cause.diagnostics.length > 0) {
          try {
            const result = await workflowBuilderApi.validateDraft(
              draft.draftId,
            );
            if (alive.current) {
              setValidation(result);
            }
          } catch {
            // Keep the original error visible below.
          }
        }
        setError(workflowErrorState(cause, undefined, 'draft'));
      }
    } finally {
      if (alive.current) {
        setPending(null);
      }
    }
  };

  const busy = pending !== null;
  const disabled = !canWrite || busy;
  const diagnostics = validation?.diagnostics ?? [];
  const order = draft ? executionOrder(draft.steps) : { items: [], cycleIds: [] };
  const topDiagnostics = topLevelDiagnostics(diagnostics);
  const selectedTemplate = templates.find((item) => item.id === templateId);
  const hasUnknownCapability =
    draft !== null &&
    contracts !== null &&
    draft.requiredCapabilities.some(
      (capability) =>
        !contracts.capabilities.some(
          (known) => `${known.id}@${known.version}` === capability,
        ),
    );

  if (permissionsKnown && !canRead) {
    return (
      <section className="page">
        <PageHeader title="Workflow builder" description="Create and publish workflow packages." />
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
                Supported files are YAML, Markdown and text files within the
                archive limits.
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

                <section className="builder-card" aria-label="Workflow profile">
                  <h3>Workflow profile</h3>
                  <div className="builder-grid">
                    <label className="field" htmlFor="builder-wf-id">
                      <span>Workflow id</span>
                      <input
                        id="builder-wf-id"
                        disabled={disabled}
                        value={draft.id}
                        onChange={(event) =>
                          applyDraft({ ...draft, id: event.target.value })
                        }
                      />
                      <span className="muted small">
                        Lowercase slug used in runs and package folders.
                      </span>
                    </label>
                    <label className="field" htmlFor="builder-wf-name">
                      <span>Workflow name</span>
                      <input
                        id="builder-wf-name"
                        disabled={disabled}
                        value={draft.name}
                        onChange={(event) =>
                          applyDraft({ ...draft, name: event.target.value })
                        }
                      />
                    </label>
                    <label className="field" htmlFor="builder-wf-version">
                      <span>Version</span>
                      <input
                        id="builder-wf-version"
                        disabled={disabled}
                        value={draft.version}
                        onChange={(event) =>
                          applyDraft({ ...draft, version: event.target.value })
                        }
                      />
                      <span className="muted small">
                        Use semantic versioning such as 1.0.0. Use a new version
                        to publish changes without overwriting an existing
                        version.
                      </span>
                    </label>
                    <label className="field" htmlFor="builder-wf-schema">
                      <span>Workflow schema</span>
                      <select
                        id="builder-wf-schema"
                        disabled={disabled}
                        value={draft.schema}
                        onChange={(event) =>
                          applyDraft({ ...draft, schema: event.target.value })
                        }
                      >
                        <option value="storyforge.workflow/v2">
                          storyforge.workflow/v2 (models, inputs, outputs)
                        </option>
                        <option value="storyforge.workflow/v1">
                          storyforge.workflow/v1 (steps and outputs only)
                        </option>
                      </select>
                      <span className="muted small">
                        v2 supports models, workflow inputs and final outputs.
                        v1 rejects inputs, models and final outputs.
                      </span>
                    </label>
                    <label className="field" htmlFor="builder-wf-category">
                      <span>Category</span>
                      <input
                        id="builder-wf-category"
                        disabled={disabled}
                        value={draft.category ?? ''}
                        onChange={(event) =>
                          applyDraft({
                            ...draft,
                            category: event.target.value || null,
                          })
                        }
                      />
                    </label>
                    <label className="field" htmlFor="builder-wf-subcategory">
                      <span>Subcategory</span>
                      <input
                        id="builder-wf-subcategory"
                        disabled={disabled}
                        value={draft.subcategory ?? ''}
                        onChange={(event) =>
                          applyDraft({
                            ...draft,
                            subcategory: event.target.value || null,
                          })
                        }
                      />
                    </label>
                    <label
                      className="field builder-config-wide"
                      htmlFor="builder-wf-description"
                    >
                      <span>Description</span>
                      <textarea
                        id="builder-wf-description"
                        rows={3}
                        disabled={disabled}
                        value={draft.description}
                        onChange={(event) =>
                          applyDraft({
                            ...draft,
                            description: event.target.value,
                          })
                        }
                      />
                    </label>
                  </div>
                  <details className="builder-advanced">
                    <summary>Workflow metadata</summary>
                    <KeyValueEditor
                      label="Workflow metadata"
                      entries={draft.metadata ?? {}}
                      disabled={disabled}
                      addLabel="Add metadata entry"
                      onChange={(entries) =>
                        applyDraft({ ...draft, metadata: entries })
                      }
                    />
                  </details>
                </section>

                <section className="builder-card" aria-label="Required capabilities">
                  <h3>Required capabilities</h3>
                  <p className="muted small">
                    Capabilities declare what the host runtime must provide.
                    Choosing a step type adds its capabilities automatically.
                    Credentials and provider secrets never belong in a workflow.
                  </p>
                  <div className="builder-capabilities">
                    {(contracts?.capabilities ?? []).map((capability) => {
                      const key = `${capability.id}@${capability.version}`;
                      const checked = draft.requiredCapabilities.includes(key);
                      return (
                        <label
                          key={key}
                          className="checkbox-field builder-dependency"
                          htmlFor={`builder-cap-${key}`}
                        >
                          <input
                            id={`builder-cap-${key}`}
                            type="checkbox"
                            disabled={disabled}
                            checked={checked}
                            onChange={(event) =>
                              applyDraft({
                                ...draft,
                                requiredCapabilities: event.target.checked
                                  ? [...new Set([...draft.requiredCapabilities, key])]
                                  : draft.requiredCapabilities.filter(
                                      (item) => item !== key,
                                    ),
                              })
                            }
                          />
                          <span>
                            <strong>{key}</strong>{' '}
                            <span className="muted small">
                              {capability.description}
                            </span>
                          </span>
                        </label>
                      );
                    })}
                  </div>
                  {hasUnknownCapability && (
                    <div className="notice notice-warning">
                      <p>
                        This workflow requires capabilities that this host does
                        not list:
                      </p>
                      <ul className="builder-diagnostics">
                        {draft.requiredCapabilities
                          .filter(
                            (capability) =>
                              !contracts?.capabilities.some(
                                (known) =>
                                  `${known.id}@${known.version}` === capability,
                              ),
                          )
                          .map((capability) => (
                            <li key={capability}>
                              <code>{capability}</code>{' '}
                              <button
                                type="button"
                                className="link-button"
                                disabled={disabled}
                                onClick={() =>
                                  applyDraft({
                                    ...draft,
                                    requiredCapabilities:
                                      draft.requiredCapabilities.filter(
                                        (item) => item !== capability,
                                      ),
                                  })
                                }
                              >
                                Remove
                              </button>
                            </li>
                          ))}
                      </ul>
                    </div>
                  )}
                </section>

                <section className="builder-section" aria-label="Models">
                  <div className="builder-section-head">
                    <h3>Models</h3>
                    <button
                      type="button"
                      disabled={disabled}
                      onClick={() => applyDraft(addModel(draft))}
                    >
                      Add model
                    </button>
                  </div>
                  <p className="muted small">
                    Models describe the shape of inputs, step ports and outputs.
                    They become model YAML files in the package.
                  </p>
                  {draft.models.length === 0 && (
                    <EmptyState>
                      No models yet. Add a model to describe data that enters or
                      leaves a step.
                    </EmptyState>
                  )}
                  {draft.models.map((_, index) => (
                    <WorkflowBuilderModelEditor
                      key={`${draft.draftId}-model-${index}`}
                      draft={draft}
                      modelIndex={index}
                      diagnostics={diagnostics}
                      disabled={disabled}
                      onChange={applyDraft}
                      onRemove={() =>
                        applyDraft({
                          ...draft,
                          models: draft.models.filter(
                            (__, itemIndex) => itemIndex !== index,
                          ),
                        })
                      }
                    />
                  ))}
                </section>

                <section className="builder-section" aria-label="Workflow inputs">
                  <div className="builder-card">
                    <div className="builder-card-head">
                      <h3>Inputs</h3>
                      <button
                        type="button"
                        disabled={disabled}
                        onClick={() => {
                          const name = uniqueId(
                            'input',
                            draft.inputs.map((input) => input.name),
                          );
                          applyDraft({
                            ...draft,
                            inputs: [
                              ...draft.inputs,
                              {
                                name,
                                model: draft.models[0]?.path ?? '',
                                required: true,
                                description: '',
                              },
                            ],
                          });
                        }}
                      >
                        Add input
                      </button>
                    </div>
                    <p className="muted small">
                      Inputs are values supplied when a run starts. Each input
                      names a model in this package.
                    </p>
                    {draft.inputs.length === 0 && (
                      <p className="muted small">This workflow has no inputs.</p>
                    )}
                    {draft.inputs.map((input, index) => {
                      const idPrefix = `builder-input-${index}`;
                      return (
                        <div className="builder-connection" key={index}>
                          <div className="builder-grid">
                            <label className="field" htmlFor={`${idPrefix}-name`}>
                              <span>Input name</span>
                              <input
                                id={`${idPrefix}-name`}
                                disabled={disabled}
                                value={input.name}
                                onChange={(event) => {
                                  const oldName = input.name;
                                  const newName = event.target.value;
                                  applyDraft({
                                    ...draft,
                                    inputs: draft.inputs.map((item, itemIndex) =>
                                      itemIndex === index
                                        ? { ...item, name: newName }
                                        : item,
                                    ),
                                    steps:
                                      oldName && newName !== oldName
                                        ? draft.steps.map((step) => ({
                                            ...step,
                                            inputs: step.inputs.map(
                                              (stepInput) =>
                                                stepInput.from ===
                                                `inputs.${oldName}`
                                                  ? {
                                                      ...stepInput,
                                                      from: `inputs.${newName}`,
                                                    }
                                                  : stepInput,
                                            ),
                                          }))
                                        : draft.steps,
                                  });
                                }}
                              />
                            </label>
                            <label className="field" htmlFor={`${idPrefix}-model`}>
                              <span>Input model</span>
                              <select
                                id={`${idPrefix}-model`}
                                disabled={disabled}
                                value={input.model}
                                onChange={(event) => {
                                  const modelPath = event.target.value;
                                  applyDraft({
                                    ...draft,
                                    inputs: draft.inputs.map((item, itemIndex) =>
                                      itemIndex === index
                                        ? { ...item, model: modelPath }
                                        : item,
                                    ),
                                    steps: draft.steps.map((step) => ({
                                      ...step,
                                      inputs: step.inputs.map((stepInput) =>
                                        stepInput.from === `inputs.${input.name}`
                                          ? {
                                              ...stepInput,
                                              model: modelPath,
                                            }
                                          : stepInput,
                                      ),
                                    })),
                                  });
                                }}
                              >
                                <option value="">Select a model</option>
                                {draft.models.map((model) => (
                                  <option key={model.path} value={model.path}>
                                    {model.id} — {model.kind} ({model.path})
                                  </option>
                                ))}
                                {input.model &&
                                  !draft.models.some(
                                    (model) => model.path === input.model,
                                  ) && (
                                    <option value={input.model}>
                                      {input.model} (missing)
                                    </option>
                                  )}
                              </select>
                            </label>
                            <label
                              className="field checkbox-field"
                              htmlFor={`${idPrefix}-required`}
                            >
                              <input
                                id={`${idPrefix}-required`}
                                type="checkbox"
                                disabled={disabled}
                                checked={input.required}
                                onChange={(event) =>
                                  applyDraft({
                                    ...draft,
                                    inputs: draft.inputs.map((item, itemIndex) =>
                                      itemIndex === index
                                        ? {
                                            ...item,
                                            required: event.target.checked,
                                          }
                                        : item,
                                    ),
                                  })
                                }
                              />
                              <span>Required at run start</span>
                            </label>
                            <label
                              className="field"
                              htmlFor={`${idPrefix}-description`}
                            >
                              <span>Input description</span>
                              <input
                                id={`${idPrefix}-description`}
                                disabled={disabled}
                                value={input.description ?? ''}
                                onChange={(event) =>
                                  applyDraft({
                                    ...draft,
                                    inputs: draft.inputs.map((item, itemIndex) =>
                                      itemIndex === index
                                        ? {
                                            ...item,
                                            description: event.target.value,
                                          }
                                        : item,
                                    ),
                                  })
                                }
                              />
                            </label>
                          </div>
                          <div className="actions">
                            <button
                              type="button"
                              className="danger"
                              disabled={disabled}
                              onClick={() => {
                                const removedName = input.name;
                                applyDraft({
                                  ...draft,
                                  inputs: draft.inputs.filter(
                                    (_, itemIndex) => itemIndex !== index,
                                  ),
                                  steps: removedName
                                    ? draft.steps.map((step) => ({
                                        ...step,
                                        inputs: step.inputs.map((stepInput) =>
                                          stepInput.from ===
                                          `inputs.${removedName}`
                                            ? { ...stepInput, from: null }
                                            : stepInput,
                                        ),
                                      }))
                                    : draft.steps,
                                });
                              }}
                            >
                              Remove input {input.name}
                            </button>
                          </div>
                        </div>
                      );
                    })}
                  </div>
                </section>

                <section className="builder-section" aria-label="Final outputs">
                  <div className="builder-card">
                    <div className="builder-card-head">
                      <h3>Final outputs</h3>
                      <button
                        type="button"
                        disabled={disabled}
                        onClick={() => {
                          const name = uniqueId(
                            'output',
                            draft.outputs.map((output) => output.name),
                          );
                          const firstOutput = draft.steps.find(
                            (step) => step.outputs.length > 0,
                          )?.outputs[0];
                          applyDraft({
                            ...draft,
                            schema:
                              draft.schema === 'storyforge.workflow/v1'
                                ? 'storyforge.workflow/v2'
                                : draft.schema,
                            outputs: [
                              ...draft.outputs,
                              {
                                name,
                                model: firstOutput?.model ?? '',
                                from: firstOutput
                                  ? `${draft.steps.find((step) => step.outputs.includes(firstOutput))?.id}.${firstOutput.name}`
                                  : '',
                              },
                            ],
                          });
                        }}
                      >
                        Add output
                      </button>
                    </div>
                    <p className="muted small">
                      Final outputs expose a step output as a workflow result.
                      Outputs need schema storyforge.workflow/v2 and a non-empty
                      list for publish.
                    </p>
                    {draft.schema === 'storyforge.workflow/v1' &&
                      draft.outputs.length > 0 && (
                        <div className="notice notice-warning">
                          <p>
                            Final outputs require storyforge.workflow/v2. Change
                            the workflow schema or remove the outputs.
                          </p>
                        </div>
                      )}
                    {draft.outputs.length === 0 && (
                      <p className="muted small">
                        This workflow has no final outputs. Publishing warns
                        until you add at least one.
                      </p>
                    )}
                    {draft.outputs.map((output, index) => {
                      const idPrefix = `builder-output-${index}`;
                      const options = draft.steps.flatMap((step) =>
                        step.outputs.map((stepOutput) => ({
                          value: `${step.id}.${stepOutput.name}`,
                          label: `${step.id}.${stepOutput.name}`,
                          model: stepOutput.model,
                        })),
                      );
                      const fromOption = options.find(
                        (option) => option.value === output.from,
                      );
                      return (
                        <div className="builder-connection" key={index}>
                          <div className="builder-grid">
                            <label className="field" htmlFor={`${idPrefix}-name`}>
                              <span>Output name</span>
                              <input
                                id={`${idPrefix}-name`}
                                disabled={disabled}
                                value={output.name}
                                onChange={(event) =>
                                  applyDraft({
                                    ...draft,
                                    outputs: draft.outputs.map((item, itemIndex) =>
                                      itemIndex === index
                                        ? { ...item, name: event.target.value }
                                        : item,
                                    ),
                                  })
                                }
                              />
                            </label>
                            <label className="field" htmlFor={`${idPrefix}-from`}>
                              <span>Reads step output</span>
                              <select
                                id={`${idPrefix}-from`}
                                disabled={disabled}
                                value={output.from}
                                onChange={(event) => {
                                  const from = event.target.value;
                                  const selected = options.find(
                                    (option) => option.value === from,
                                  );
                                  applyDraft({
                                    ...draft,
                                    outputs: draft.outputs.map((item, itemIndex) =>
                                      itemIndex === index
                                        ? {
                                            ...item,
                                            from,
                                            model:
                                              selected?.model ?? item.model,
                                          }
                                        : item,
                                    ),
                                  });
                                }}
                              >
                                <option value="">Select a step output</option>
                                {options.map((option) => (
                                  <option key={option.value} value={option.value}>
                                    {option.label}
                                  </option>
                                ))}
                                {output.from && !fromOption && (
                                  <option value={output.from}>
                                    {output.from} (unavailable)
                                  </option>
                                )}
                              </select>
                            </label>
                            <label className="field" htmlFor={`${idPrefix}-model`}>
                              <span>Output model</span>
                              <select
                                id={`${idPrefix}-model`}
                                disabled={disabled || Boolean(output.from)}
                                value={output.model}
                                onChange={(event) =>
                                  applyDraft({
                                    ...draft,
                                    outputs: draft.outputs.map((item, itemIndex) =>
                                      itemIndex === index
                                        ? { ...item, model: event.target.value }
                                        : item,
                                    ),
                                  })
                                }
                              >
                                <option value="">Select a model</option>
                                {draft.models.map((model) => (
                                  <option key={model.path} value={model.path}>
                                    {model.id} — {model.kind} ({model.path})
                                  </option>
                                ))}
                                {output.model &&
                                  !draft.models.some(
                                    (model) => model.path === output.model,
                                  ) && (
                                    <option value={output.model}>
                                      {output.model} (missing)
                                    </option>
                                  )}
                              </select>
                              <span className="muted small">
                                {output.from
                                  ? 'The selected step output sets the model.'
                                  : 'Select a step output to set the model.'}
                              </span>
                            </label>
                          </div>
                          <div className="actions">
                            <button
                              type="button"
                              className="danger"
                              disabled={disabled}
                              onClick={() =>
                                applyDraft({
                                  ...draft,
                                  outputs: draft.outputs.filter(
                                    (_, itemIndex) => itemIndex !== index,
                                  ),
                                })
                              }
                            >
                              Remove output {output.name}
                            </button>
                          </div>
                        </div>
                      );
                    })}
                  </div>
                </section>

                <section className="builder-section" aria-label="Steps">
                  <div className="builder-section-head">
                    <h3>Steps</h3>
                    <button
                      type="button"
                      disabled={disabled || !contracts}
                      onClick={() => {
                        const next = addStep(draft, contracts);
                        if (next) {
                          applyDraft(next);
                        }
                      }}
                    >
                      Add step
                    </button>
                  </div>
                  <p className="muted small">
                    Steps run in dependency order. Each step uses a declared
                    step type contract with typed ports and configuration.
                  </p>
                  {draft.steps.length === 0 && (
                    <EmptyState>
                      No steps yet. Select Add step to start with a step type.
                    </EmptyState>
                  )}
                  {draft.steps.map((_, index) => (
                    <WorkflowBuilderStepEditor
                      key={`${draft.draftId}-step-${index}`}
                      draft={draft}
                      stepIndex={index}
                      contracts={contracts}
                      diagnostics={diagnostics}
                      disabled={disabled}
                      onChange={applyDraft}
                      onMoveUp={() =>
                        applyDraft({
                          ...draft,
                          steps: moveItem(draft.steps, index, index - 1),
                        })
                      }
                      onMoveDown={() =>
                        applyDraft({
                          ...draft,
                          steps: moveItem(draft.steps, index, index + 1),
                        })
                      }
                      onRemove={() =>
                        applyDraft(removeStep(draft, index))
                      }
                    />
                  ))}
                </section>

                <section className="builder-card" aria-label="Structure preview">
                  <h3>Structure and execution order</h3>
                  <p className="muted small">
                    Steps run one at a time in dependency order. Steps with no
                    dependency between them keep their listed order. Conditional
                    steps run only when their condition is true; otherwise they
                    are skipped.
                  </p>
                  {order.cycleIds.length > 0 && (
                    <div className="notice notice-warning">
                      <p>
                        Dependency cycle detected among:{' '}
                        {order.cycleIds.join(', ')}. Change dependencies before
                        you publish.
                      </p>
                    </div>
                  )}
                  {draft.steps.length === 0 ? (
                    <p className="muted small">No steps to preview.</p>
                  ) : (
                    <ol className="builder-order-list">
                      {order.items.map((item) => (
                        <li key={item.step.id || `step-${item.position ?? 0}`}>
                          <div className="builder-order-head">
                            <strong>
                              {item.position !== null
                                ? `${item.position}. ${item.step.id}`
                                : `${item.step.id} (cycle)`}
                            </strong>
                            <span className="muted small">
                              {item.step.type}@{item.step.version}
                            </span>
                          </div>
                          {item.step.description && (
                            <p>{item.step.description}</p>
                          )}
                          <p className="muted small">
                            {item.step.dependsOn.length > 0
                              ? `Runs after: ${item.step.dependsOn.join(', ')}.`
                              : 'No dependencies.'}
                            {item.step.when
                              ? ` Condition: ${item.step.when}; skipped when false.`
                              : ''}
                          </p>
                        </li>
                      ))}
                    </ol>
                  )}
                  <div className="builder-outputs-preview">
                    <h4>Final outputs</h4>
                    {draft.outputs.length === 0 ? (
                      <p className="muted small">No final outputs declared.</p>
                    ) : (
                      <ul className="builder-order-outputs">
                        {draft.outputs.map((output) => (
                          <li key={output.name}>
                            <code>{output.name}</code> reads{' '}
                            <code>{output.from || '(not set)'}</code> · model{' '}
                            <code>{output.model || '(not set)'}</code>
                          </li>
                        ))}
                      </ul>
                    )}
                  </div>
                </section>

                <section className="builder-card" aria-label="Draft test run">
                  <h3>Draft test run</h3>
                  <p className="muted small">
                    Starts a real run of the current draft through the normal
                    run pipeline. The test uses a draft version such as{' '}
                    <code>{draft.version || '(no version)'}-draft</code> (with a
                    numeric suffix when that version is already published), is
                    not published, and does not change published versions or
                    runs.
                  </p>
                  {!canRun && (
                    <div className="notice notice-warning">
                      <p>
                        Starting a draft test run needs the workflow.execute
                        permission and run scope.
                      </p>
                    </div>
                  )}
                  <div className="builder-grid">
                    <label className="field" htmlFor="builder-test-project">
                      <span>Project</span>
                      <select
                        id="builder-test-project"
                        disabled={busy || !canRun}
                        value={projectId}
                        onChange={(event) => setProjectId(event.target.value)}
                      >
                        <option value="">Select an active project</option>
                        {projects.map((project) => (
                          <option key={project.projectId} value={project.projectId}>
                            {project.name} ({project.projectId})
                          </option>
                        ))}
                      </select>
                      {projects.length === 0 && (
                        <span className="muted small">
                          No active projects. <Link to="/projects">Create a project</Link>{' '}
                          first.
                        </span>
                      )}
                    </label>
                  </div>
                  {draft.inputs.length === 0 ? (
                    <p className="muted small">
                      This workflow has no inputs. The run only needs a project.
                    </p>
                  ) : (
                    <div className="builder-test-inputs">
                      {draft.inputs.map((input) => {
                        const model = findModel(draft.models, input.model);
                        const fieldError = testErrors[input.name];
                        const fieldId = `builder-test-input-${input.name}`;
                        const placeholder =
                          model?.kind === 'text'
                            ? 'Write test text'
                            : JSON.stringify(skeletonForModel(model), null, 2);
                        return (
                          <div className="field" key={input.name}>
                            <label htmlFor={fieldId}>
                              <span className="field-name">
                                {input.name}
                                {input.required && (
                                  <strong className="required"> required</strong>
                                )}
                                <span className="muted"> · {input.model}</span>
                              </span>
                              {input.description && (
                                <span className="muted small">
                                  {input.description}
                                </span>
                              )}
                            </label>
                            <textarea
                              id={fieldId}
                              rows={model?.kind === 'text' ? 4 : 5}
                              spellCheck={model?.kind === 'text'}
                              disabled={busy || !canRun}
                              placeholder={placeholder}
                              value={testInputs[input.name] ?? ''}
                              aria-invalid={fieldError ? true : undefined}
                              aria-describedby={
                                fieldError ? `${fieldId}-error` : undefined
                              }
                              onChange={(event) => {
                                setTestInputs((current) => ({
                                  ...current,
                                  [input.name]: event.target.value,
                                }));
                                if (fieldError) {
                                  setTestErrors((current) => {
                                    const next = { ...current };
                                    delete next[input.name];
                                    return next;
                                  });
                                }
                              }}
                            />
                            {fieldError && (
                              <p
                                id={`${fieldId}-error`}
                                className="field-error"
                                role="alert"
                              >
                                {fieldError}
                              </p>
                            )}
                          </div>
                        );
                      })}
                      <div className="actions">
                        <button
                          type="button"
                          disabled={busy || !canRun}
                          onClick={() =>
                            setTestInputs(initialTestInputText(draft))
                          }
                        >
                          Reset test inputs
                        </button>
                      </div>
                    </div>
                  )}
                  {testRun && (
                    <div className="notice notice-success" role="status">
                      <p>
                        Draft test run {testRun.runId} is {testRun.status}.{' '}
                        <Link
                          to={`/runs/${encodeURIComponent(testRun.runId)}`}
                        >
                          Open test run
                        </Link>
                      </p>
                    </div>
                  )}
                  <div className="actions">
                    <BusyButton
                      className="primary"
                      busy={
                        pending === 'Starting draft test run…' ||
                        pending === 'Saving…'
                      }
                      busyLabel={pending ?? 'Working…'}
                      disabled={busy || !canRun || !projectId}
                      onClick={() => void startDraftTest()}
                    >
                      Start draft test run
                    </BusyButton>
                    <span className="muted small">
                      Test runs are distinct from published runs and are labeled
                      with the -draft version.
                    </span>
                  </div>
                </section>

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

                <section className="builder-card builder-lifecycle">
                  <h3>Publish lifecycle</h3>
                  <p className="muted small">
                    Save edits as a draft. Validate the draft, then publish a new
                    version for this organization only. A published id@version
                    is never overwritten; change the version to publish another
                    iteration.
                  </p>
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
                      Validate draft
                    </BusyButton>
                    <BusyButton
                      className="primary"
                      busy={pending === 'Publishing…'}
                      busyLabel="Publishing…"
                      disabled={disabled}
                      onClick={() => void publishDraft()}
                    >
                      Publish new version
                    </BusyButton>
                  </div>
                </section>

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
