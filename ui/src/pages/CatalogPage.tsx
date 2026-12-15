import { Fragment, useEffect, useRef, useState } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router-dom';
import {
  api,
  type Diagnostic,
  type ProjectSummary,
  type WorkflowDetail,
  type WorkflowSummary,
} from '../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  errorState,
  messageError,
  type ErrorState,
} from '../components/Feedback';
import { PageHeader } from '../components/PageHeader';
import { WorkflowInputEditor } from '../components/WorkflowInputEditor';
import { errorMessage } from '../lib/format';
import { uploadDownloadUrl } from '../lib/projectUploads';
import { uploadInputKind, uploadReferenceValue } from '../lib/uploadInput';
import {
  createInputDraft,
  draftFromObject,
  findInputModel,
  formDraftToJsonText,
  inputDraftToValue,
  isFormModel,
  objectFromUpload,
  serverInputErrors,
  type InputDraft,
} from '../lib/workflowInputs';

function newIdempotencyKey(): string {
  if (typeof crypto !== 'undefined' && typeof crypto.randomUUID === 'function') {
    return crypto.randomUUID();
  }
  return `start-${Date.now()}-${Math.random().toString(36).slice(2)}`;
}

export function CatalogPage() {
  const navigate = useNavigate();
  const [search] = useSearchParams();
  const [packages, setPackages] = useState<WorkflowSummary[]>([]);
  const [projects, setProjects] = useState<ProjectSummary[]>([]);
  const [projectId, setProjectId] = useState(search.get('project') ?? '');
  const [diagnostics, setDiagnostics] = useState<Diagnostic[]>([]);
  const [selected, setSelected] = useState<WorkflowDetail | null>(null);
  const [drafts, setDrafts] = useState<Record<string, InputDraft>>({});
  const [inputErrors, setInputErrors] = useState<Record<string, string>>({});
  const [error, setError] = useState<ErrorState | null>(null);
  const [loading, setLoading] = useState(true);
  const [busy, setBusy] = useState(false);
  const [openingId, setOpeningId] = useState<string | null>(null);
  const [uploadError, setUploadError] = useState<ErrorState | null>(null);
  const [uploadNotice, setUploadNotice] = useState<string | null>(null);
  const [uploadBusy, setUploadBusy] = useState<string | null>(null);
  const uploadId = search.get('upload');
  const alive = useRef(true);
  const loadRequest = useRef(0);
  const busyRef = useRef(false);
  const idempotencyRef = useRef<{ signature: string; key: string } | null>(null);
  const formRef = useRef({ selected, projectId, drafts });
  formRef.current = { selected, projectId, drafts };

  const load = async () => {
    if (!alive.current) {
      return;
    }
    const request = ++loadRequest.current;
    setLoading(true);
    setError(null);
    try {
      const [response, list] = await Promise.all([
        api.listWorkflows(),
        api.listProjects(false, 200),
      ]);
      const requested = search.get('project');
      let available = list;
      if (requested && !list.some((project) => project.projectId === requested)) {
        try {
          const detail = await api.getProject(requested);
          if (detail.project.status === 'active') {
            available = [
              {
                projectId: detail.project.projectId,
                name: detail.project.name,
                description: detail.project.description ?? null,
                status: detail.project.status,
                runCount: 0,
                createdAt: detail.project.createdAt,
                updatedAt: detail.project.updatedAt,
              },
              ...list,
            ];
          }
        } catch {
          // Keep the active list when the requested project is missing or archived.
        }
      }
      if (!alive.current || request !== loadRequest.current) {
        return;
      }
      setPackages(response.packages);
      setDiagnostics(response.diagnostics);
      setProjects(available);
      setProjectId((current) =>
        available.some((project) => project.projectId === current) ? current : '',
      );
    } catch (cause) {
      if (alive.current && request === loadRequest.current) {
        setError(errorState(cause, () => void load()));
      }
    } finally {
      if (alive.current && request === loadRequest.current) {
        setLoading(false);
      }
    }
  };

  useEffect(() => {
    alive.current = true;
    void load();
    return () => {
      alive.current = false;
      loadRequest.current += 1;
    };
  }, []);

  const updateDraft = (inputName: string, draft: InputDraft) => {
    setDrafts((current) => ({ ...current, [inputName]: draft }));
    setInputErrors((current) => {
      const next: Record<string, string> = {};
      for (const [key, value] of Object.entries(current)) {
        if (key !== inputName && !key.startsWith(`${inputName}.`)) {
          next[key] = value;
        }
      }
      return next;
    });
  };

  const clearInputErrors = (inputName: string) => {
    setInputErrors((current) => {
      const next: Record<string, string> = {};
      for (const [key, value] of Object.entries(current)) {
        if (key !== inputName && !key.startsWith(`${inputName}.`)) {
          next[key] = value;
        }
      }
      return next;
    });
  };

  const errorsForInput = (inputName: string): Record<string, string> => {
    const result: Record<string, string> = {};
    for (const [key, value] of Object.entries(inputErrors)) {
      if (key === inputName) {
        result[''] = value;
      } else if (key.startsWith(`${inputName}.`)) {
        result[key.slice(inputName.length + 1)] = value;
      }
    }
    return result;
  };

  const useUploadedFile = async (
    input: WorkflowDetail['inputs'][number],
  ) => {
    if (!alive.current || !uploadId || !projectId || !selected) {
      return;
    }
    setUploadError(null);
    setUploadNotice(null);
    setUploadBusy(input.name);
    try {
      const kind = uploadInputKind(selected, input.name);
      if (kind === 'binary') {
        const reference = uploadReferenceValue(uploadId);
        if (!reference) {
          setUploadError(
            messageError('The uploaded file is missing an artifact id.'),
          );
          return;
        }
        updateDraft(input.name, { mode: 'json', text: reference });
        setUploadNotice(
          `Filled "${input.name}" with the uploaded file reference.`,
        );
        return;
      }
      const text = await api.artifactContent(
        uploadDownloadUrl(projectId, uploadId),
      );
      if (!alive.current) {
        return;
      }
      if (kind === 'text') {
        updateDraft(input.name, { mode: 'text', text });
        setUploadNotice(`Filled "${input.name}" from the uploaded file.`);
        return;
      }
      const mapped = objectFromUpload(selected, input.name, text);
      if ('error' in mapped) {
        setUploadError(messageError(mapped.error));
        return;
      }
      const model = findInputModel(selected, input.name);
      const nextDraft =
        isFormModel(model) && model
          ? draftFromObject(model, mapped.value)
          : {
              mode: 'json' as const,
              text: JSON.stringify(mapped.value, null, 2),
            };
      updateDraft(input.name, nextDraft);
      if (mapped.source === 'json' && isFormModel(model) && nextDraft.mode === 'json') {
        setUploadNotice(
          'The uploaded JSON has values that need the JSON editor. Review them before you start.',
        );
        return;
      }
      const missing = model
        ? model.fields
            .filter((field) => field.required && !(field.name in mapped.value))
            .map((field) => field.name)
        : [];
      const mappingErrors = Object.entries(mapped.errors ?? {}).map(
        ([field, message]) => `${field}: ${message}`,
      );
      setUploadNotice(
        mapped.source === 'markdown'
          ? `Filled ${mapped.fields.join(', ')} from the uploaded brief.` +
            (missing.length > 0
              ? ` Still required: ${missing.join(', ')}.`
              : ' Review the values before you start.') +
            (mappingErrors.length > 0
              ? ` Could not map: ${mappingErrors.join(' ')}`
              : '')
          : `Filled "${input.name}" from the uploaded JSON file.`,
      );
    } catch (cause) {
      if (alive.current) {
        setUploadError(
          errorState(cause, () => void useUploadedFile(input)),
        );
      }
    } finally {
      if (alive.current) {
        setUploadBusy(null);
      }
    }
  };

  const switchToJson = (input: WorkflowDetail['inputs'][number]) => {
    if (!selected) {
      return;
    }
    const draft = drafts[input.name];
    const model = findInputModel(selected, input.name);
    if (!draft || draft.mode !== 'form' || !model) {
      return;
    }
    updateDraft(input.name, {
      mode: 'json',
      text: formDraftToJsonText(model, draft),
    });
  };

  const switchToForm = (input: WorkflowDetail['inputs'][number]) => {
    if (!selected) {
      return;
    }
    const draft = drafts[input.name];
    const model = findInputModel(selected, input.name);
    if (!draft || draft.mode !== 'json' || !isFormModel(model) || !model) {
      return;
    }
    const raw = draft.text.trim();
    if (!raw) {
      updateDraft(input.name, createInputDraft(model));
      return;
    }
    let parsed: unknown;
    try {
      parsed = JSON.parse(raw);
    } catch {
      setInputErrors((current) => ({
        ...current,
        [input.name]: `Input "${input.name}" is not valid JSON.`,
      }));
      return;
    }
    if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) {
      setInputErrors((current) => ({
        ...current,
        [input.name]: `Input "${input.name}" must be a JSON object.`,
      }));
      return;
    }
    const next = draftFromObject(model, parsed as Record<string, unknown>);
    if (next.mode !== 'form') {
      setInputErrors((current) => ({
        ...current,
        [input.name]:
          'The JSON values do not fit the model form. Fix them in the JSON editor.',
      }));
      return;
    }
    updateDraft(input.name, next);
  };

  const open = async (summary: WorkflowSummary) => {
    setOpeningId(`${summary.id}@${summary.version}`);
    setError(null);
    setSelected(null);
    setDrafts({});
    setInputErrors({});
    setUploadError(null);
    setUploadNotice(null);
    idempotencyRef.current = null;
    try {
      const detail = await api.getWorkflow(summary.id, summary.version);
      setSelected(detail);
      setDrafts(
        Object.fromEntries(
          detail.inputs.map((input) => [
            input.name,
            createInputDraft(findInputModel(detail, input.name)),
          ]),
        ),
      );
    } catch (cause) {
      setError(errorState(cause, () => void open(summary)));
    } finally {
      setOpeningId(null);
    }
  };

  const start = async () => {
    if (busyRef.current) {
      return;
    }
    const {
      selected: currentSelected,
      projectId: currentProjectId,
      drafts: currentDrafts,
    } = formRef.current;
    if (!currentSelected) {
      return;
    }

    if (!currentProjectId) {
      setError(messageError('Select a project before you start a run.'));
      return;
    }

    const values: Record<string, unknown> = {};
    const nextErrors: Record<string, string> = {};
    for (const input of currentSelected.inputs) {
      const model = findInputModel(currentSelected, input.name);
      const draft = currentDrafts[input.name] ?? createInputDraft(model);
      const result = inputDraftToValue(currentSelected, input, draft);
      if (result.error) {
        nextErrors[input.name] = result.error;
      }
      if (result.errors) {
        for (const [path, message] of Object.entries(result.errors)) {
          if (path === '') {
            if (!nextErrors[input.name]) {
              nextErrors[input.name] = message;
            }
          } else {
            const top = path.split(/[.[]/)[0];
            const key = `${input.name}.${top}`;
            if (!nextErrors[key]) {
              nextErrors[key] = message;
            }
          }
        }
      }
      if (result.present) {
        values[input.name] = result.value;
      }
    }
    if (Object.keys(nextErrors).length > 0) {
      setInputErrors(nextErrors);
      setError(null);
      return;
    }

    const request = {
      workflowId: currentSelected.id,
      version: currentSelected.version,
      inputs: values,
      projectId: currentProjectId,
    };
    const signature = JSON.stringify(request);
    let keyEntry = idempotencyRef.current;
    if (!keyEntry || keyEntry.signature !== signature) {
      keyEntry = { signature, key: newIdempotencyKey() };
      idempotencyRef.current = keyEntry;
    }

    busyRef.current = true;
    setBusy(true);
    setError(null);
    setInputErrors({});
    try {
      const run = await api.startRun(request, keyEntry.key);
      idempotencyRef.current = null;
      navigate(`/runs/${run.runId}`);
    } catch (cause) {
      const fieldErrors = serverInputErrors(
        errorMessage(cause),
        currentSelected,
      );
      if (Object.keys(fieldErrors).length > 0) {
        setInputErrors(fieldErrors);
      }
      setError(errorState(cause, () => void start()));
    } finally {
      busyRef.current = false;
      setBusy(false);
    }
  };

  return (
    <section className="page">
      <PageHeader
        title="Workflows"
        description="Packages this host can run."
        actions={
          <Link
            to={
              selected
                ? `/runs?workflow=${encodeURIComponent(`${selected.id}@${selected.version}`)}`
                : '/runs'
            }
          >
            Recent runs
          </Link>
        }
      />

      {error !== null && <ErrorNotice error={error} />}

      {loading && packages.length === 0 ? (
        <LoadingState label="Loading workflows…" />
      ) : error !== null && packages.length === 0 ? null : (
      <div className="catalog">
        <ul className="package-list">
          {packages.map((item) => {
            const key = `${item.id}@${item.version}`;
            const opening = openingId === key;
            return (
              <li key={key}>
                <BusyButton
                  className={selected?.id === item.id ? 'package-card selected' : 'package-card'}
                  busy={opening}
                  disabled={openingId !== null}
                  onClick={() => void open(item)}
                >
                  <span className="package-name">{item.name}</span>
                  <span className="muted">
                    {item.id}@{item.version}
                  </span>
                  <span className="package-description">{item.description}</span>
                  {item.metadata.domain && (
                    <span className="tag">{item.metadata.domain}</span>
                  )}
                  {opening && <span className="muted small">Loading details…</span>}
                </BusyButton>
              </li>
            );
          })}
          {packages.length === 0 && error === null && (
            <li>
              <EmptyState>No valid workflow packages were found.</EmptyState>
            </li>
          )}
        </ul>

        {selected ? (
          <article className="card package-detail">
            <h2>{selected.name}</h2>
            <p className="muted">
              {selected.id}@{selected.version} · {selected.schema} · {selected.runtimeContract}
            </p>
            <p>{selected.description}</p>
            {Object.keys(selected.metadata).length > 0 && (
              <dl className="facts">
                {Object.entries(selected.metadata).map(([key, value]) => (
                  <Fragment key={key}>
                    <dt>{key}</dt>
                    <dd>{value}</dd>
                  </Fragment>
                ))}
              </dl>
            )}

            <label className="field">
              <span>Project</span>
              <select
                value={projectId}
                onChange={(event) => setProjectId(event.target.value)}
              >
                <option value="">Select a project</option>
                {projects.map((project) => (
                  <option key={project.projectId} value={project.projectId}>
                    {project.name}
                  </option>
                ))}
              </select>
            </label>
            {projects.length === 0 && (
              <p className="muted small">
                No active projects. <Link to="/projects">Create one</Link> before you
                start a run.
              </p>
            )}

            <h3>Inputs</h3>
            {uploadId && projectId && (
              <p className="muted small">
                Uploaded project file available. Use it to fill an input below.
              </p>
            )}
            {uploadError !== null && <ErrorNotice error={uploadError} />}
            {uploadNotice && (
              <p className="notice notice-success" role="status">
                {uploadNotice}
              </p>
            )}
            {selected.inputs.length === 0 ? (
              <p className="muted">This package takes no inputs.</p>
            ) : (
              <div className="inputs">
                {selected.inputs.map((input) => {
                  const model = findInputModel(selected, input.name);
                  const draft =
                    drafts[input.name] ?? createInputDraft(model);
                  return (
                    <WorkflowInputEditor
                      key={input.name}
                      input={input}
                      model={model}
                      draft={draft}
                      errors={errorsForInput(input.name)}
                      disabled={busy}
                      uploadAction={
                        uploadId && projectId ? (
                          <BusyButton
                            busy={uploadBusy === input.name}
                            busyLabel="Loading upload…"
                            disabled={uploadBusy !== null && uploadBusy !== input.name}
                            aria-label={`Use uploaded file for ${input.name}`}
                            onClick={() => void useUploadedFile(input)}
                          >
                            Use uploaded file
                          </BusyButton>
                        ) : undefined
                      }
                      onDraftChange={(next) => updateDraft(input.name, next)}
                      onErrorClear={() => clearInputErrors(input.name)}
                      onSwitchToJson={() => switchToJson(input)}
                      onSwitchToForm={() => switchToForm(input)}
                    />
                  );
                })}
              </div>
            )}

            <h3>Final outputs</h3>
            {selected.outputs.length === 0 ? (
              <p className="muted">This package declares no final outputs.</p>
            ) : (
              <ul className="outputs">
                {selected.outputs.map((output) => (
                  <li key={output.name}>
                    <strong>{output.name}</strong>{' '}
                    <span className="muted">
                      {output.model} · from {output.from}
                    </span>
                  </li>
                ))}
              </ul>
            )}

            <BusyButton
              className="primary"
              busy={busy}
              busyLabel="Starting…"
              disabled={!projectId}
              onClick={() => void start()}
            >
              Start run
            </BusyButton>

            <h3>Models</h3>
            {selected.models.length === 0 ? (
              <p className="muted">This package declares no data models.</p>
            ) : (
              <ul className="model-list">
                {selected.models.map((model) => (
                  <li key={model.path}>
                    <strong>{model.name}</strong>{' '}
                    <span className="muted">
                      {model.path} · {model.kind} · {model.version}
                    </span>
                    <p className="muted small">{model.description}</p>
                    {model.fields.length > 0 && (
                      <p className="muted small">
                        Fields:{' '}
                        {model.fields
                          .map(
                            (field) =>
                              `${field.name} (${field.type}${field.required ? ', required' : ''})`,
                          )
                          .join(', ')}
                      </p>
                    )}
                  </li>
                ))}
              </ul>
            )}

            <h3>Steps</h3>
            <ol className="step-list">
              {selected.steps.map((step) => (
                <li key={step.id}>
                  <strong>{step.id}</strong>{' '}
                  <span className="muted">
                    {step.type}@{step.version}
                  </span>
                  {step.dependsOn.length > 0 && (
                    <span className="muted small">
                      {' '}
                      after {step.dependsOn.join(', ')}
                    </span>
                  )}
                </li>
              ))}
            </ol>
          </article>
        ) : (
          <EmptyState>Select a package to see its inputs and steps.</EmptyState>
        )}
      </div>
      )}

      {diagnostics.length > 0 && (
        <section className="card">
          <h3>Package diagnostics</h3>
          <ul className="diagnostics">
            {diagnostics.map((diagnostic, index) => (
              <li key={`${diagnostic.code}-${index}`}>
                <code>{diagnostic.code}</code> {diagnostic.message}
                {diagnostic.file && <span className="muted"> ({diagnostic.file})</span>}
              </li>
            ))}
          </ul>
        </section>
      )}
    </section>
  );
}
