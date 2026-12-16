import { useEffect, useRef, useState } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import {
  api,
  type BatchCreateRequest,
  type ProjectSummary,
  type WorkflowDetail,
  type WorkflowSummary,
} from '../api/client';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  errorState,
  messageError,
  type ErrorState,
} from './Feedback';
import { WorkflowInputEditor } from './WorkflowInputEditor';
import {
  createInputDraft,
  draftFromObject,
  findInputModel,
  formDraftToJsonText,
  inputDraftToValue,
  isFormModel,
  type InputDraft,
  type WorkflowInput,
} from '../lib/workflowInputs';

const MAX_BATCH_ITEMS = 100;

interface BatchItemDraft {
  key: number;
  drafts: Record<string, InputDraft>;
  errors: Record<string, string>;
}

interface BatchCreateFormProps {
  projects: ProjectSummary[];
  projectsLoading: boolean;
  onClose: () => void;
}

function createItemDraft(workflow: WorkflowDetail, key: number): BatchItemDraft {
  return {
    key,
    drafts: Object.fromEntries(
      workflow.inputs.map((input) => [
        input.name,
        createInputDraft(findInputModel(workflow, input.name)),
      ]),
    ),
    errors: {},
  };
}

function errorsForInput(
  errors: Record<string, string>,
  inputName: string,
): Record<string, string> {
  const result: Record<string, string> = {};
  for (const [key, value] of Object.entries(errors)) {
    if (key === inputName) {
      result[''] = value;
    } else if (key.startsWith(`${inputName}.`)) {
      result[key.slice(inputName.length + 1)] = value;
    }
  }
  return result;
}

function errorsWithoutInput(
  errors: Record<string, string>,
  inputName: string,
): Record<string, string> {
  const next: Record<string, string> = {};
  for (const [key, value] of Object.entries(errors)) {
    if (key !== inputName && !key.startsWith(`${inputName}.`)) {
      next[key] = value;
    }
  }
  return next;
}

export function BatchCreateForm({
  projects,
  projectsLoading,
  onClose,
}: BatchCreateFormProps) {
  const navigate = useNavigate();
  const [packages, setPackages] = useState<WorkflowSummary[]>([]);
  const [workflowsLoading, setWorkflowsLoading] = useState(true);
  const [workflowsError, setWorkflowsError] = useState<ErrorState | null>(null);
  const [workflowId, setWorkflowId] = useState('');
  const [version, setVersion] = useState('');
  const [projectId, setProjectId] = useState('');
  const [provider, setProvider] = useState('');
  const [model, setModel] = useState('');
  const [workflow, setWorkflow] = useState<WorkflowDetail | null>(null);
  const [workflowLoading, setWorkflowLoading] = useState(false);
  const [workflowError, setWorkflowError] = useState<ErrorState | null>(null);
  const [items, setItems] = useState<BatchItemDraft[]>([]);
  const [activeKey, setActiveKey] = useState<number | null>(null);
  const [submitError, setSubmitError] = useState<ErrorState | null>(null);
  const [busy, setBusy] = useState(false);
  const alive = useRef(true);
  const busyRef = useRef(false);
  const listRequest = useRef(0);
  const detailRequest = useRef(0);
  const nextItemKey = useRef(1);
  const headingRef = useRef<HTMLHeadingElement>(null);
  const submitRef = useRef<() => void>(() => {});

  useEffect(() => {
    alive.current = true;
    headingRef.current?.focus();
    return () => {
      alive.current = false;
      listRequest.current += 1;
      detailRequest.current += 1;
    };
  }, []);

  const loadWorkflows = async () => {
    if (!alive.current) {
      return;
    }
    const request = ++listRequest.current;
    setWorkflowsLoading(true);
    setWorkflowsError(null);
    try {
      const response = await api.listWorkflows();
      if (!alive.current || request !== listRequest.current) {
        return;
      }
      setPackages(response.packages);
    } catch (cause) {
      if (alive.current && request === listRequest.current) {
        setWorkflowsError(errorState(cause, () => void loadWorkflows()));
      }
    } finally {
      if (alive.current && request === listRequest.current) {
        setWorkflowsLoading(false);
      }
    }
  };

  useEffect(() => {
    void loadWorkflows();
  }, []);

  const loadWorkflowDetail = async (id: string, selectedVersion: string) => {
    if (!alive.current) {
      return;
    }
    const request = ++detailRequest.current;
    setWorkflowLoading(true);
    setWorkflowError(null);
    setWorkflow(null);
    setItems([]);
    setActiveKey(null);
    try {
      const detail = await api.getWorkflow(id, selectedVersion);
      if (!alive.current || request !== detailRequest.current) {
        return;
      }
      const item = createItemDraft(detail, nextItemKey.current++);
      setWorkflow(detail);
      setItems([item]);
      setActiveKey(item.key);
    } catch (cause) {
      if (alive.current && request === detailRequest.current) {
        setWorkflowError(
          errorState(cause, () => void loadWorkflowDetail(id, selectedVersion)),
        );
      }
    } finally {
      if (alive.current && request === detailRequest.current) {
        setWorkflowLoading(false);
      }
    }
  };

  useEffect(() => {
    if (!workflowId || !version) {
      detailRequest.current += 1;
      setWorkflow(null);
      setWorkflowError(null);
      setWorkflowLoading(false);
      setItems([]);
      setActiveKey(null);
      return;
    }
    void loadWorkflowDetail(workflowId, version);
  }, [workflowId, version]);

  const workflowIds = Array.from(new Set(packages.map((item) => item.id)));
  const versions = Array.from(
    new Set(
      packages
        .filter((item) => item.id === workflowId)
        .map((item) => item.version),
    ),
  );
  const activeItem =
    items.find((item) => item.key === activeKey) ?? items[0] ?? null;
  const activeIndex = activeItem
    ? items.findIndex((item) => item.key === activeItem.key)
    : -1;

  const updateItem = (
    itemKey: number,
    updater: (item: BatchItemDraft) => BatchItemDraft,
  ) => {
    setItems((current) =>
      current.map((item) => (item.key === itemKey ? updater(item) : item)),
    );
  };

  const updateDraft = (inputName: string, draft: InputDraft) => {
    if (!activeItem) {
      return;
    }
    updateItem(activeItem.key, (item) => ({
      ...item,
      drafts: { ...item.drafts, [inputName]: draft },
      errors: errorsWithoutInput(item.errors, inputName),
    }));
  };

  const clearInputErrors = (inputName: string) => {
    if (!activeItem) {
      return;
    }
    updateItem(activeItem.key, (item) => ({
      ...item,
      errors: errorsWithoutInput(item.errors, inputName),
    }));
  };

  const switchToJson = (input: WorkflowInput) => {
    if (!workflow || !activeItem) {
      return;
    }
    const draft = activeItem.drafts[input.name];
    const selectedModel = findInputModel(workflow, input.name);
    if (!draft || draft.mode !== 'form' || !selectedModel) {
      return;
    }
    updateDraft(input.name, {
      mode: 'json',
      text: formDraftToJsonText(selectedModel, draft),
    });
  };

  const switchToForm = (input: WorkflowInput) => {
    if (!workflow || !activeItem) {
      return;
    }
    const draft = activeItem.drafts[input.name];
    const selectedModel = findInputModel(workflow, input.name);
    if (
      !draft ||
      draft.mode !== 'json' ||
      !selectedModel ||
      !isFormModel(selectedModel)
    ) {
      return;
    }
    const raw = draft.text.trim();
    if (!raw) {
      updateDraft(input.name, createInputDraft(selectedModel));
      return;
    }
    let parsed: unknown;
    try {
      parsed = JSON.parse(raw);
    } catch {
      updateItem(activeItem.key, (item) => ({
        ...item,
        errors: {
          ...item.errors,
          [input.name]: `Input "${input.name}" is not valid JSON.`,
        },
      }));
      return;
    }
    if (parsed === null || typeof parsed !== 'object' || Array.isArray(parsed)) {
      updateItem(activeItem.key, (item) => ({
        ...item,
        errors: {
          ...item.errors,
          [input.name]: `Input "${input.name}" must be a JSON object.`,
        },
      }));
      return;
    }
    const next = draftFromObject(selectedModel, parsed as Record<string, unknown>);
    if (next.mode !== 'form') {
      updateItem(activeItem.key, (item) => ({
        ...item,
        errors: {
          ...item.errors,
          [input.name]:
            'The JSON values do not fit the model form. Fix them in the JSON editor.',
        },
      }));
      return;
    }
    updateDraft(input.name, next);
  };

  const addItem = () => {
    if (!workflow || !alive.current || items.length >= MAX_BATCH_ITEMS) {
      return;
    }
    const item = createItemDraft(workflow, nextItemKey.current++);
    setItems((current) => [...current, item]);
    setActiveKey(item.key);
  };

  const removeActiveItem = () => {
    if (!activeItem || items.length <= 1) {
      return;
    }
    const next = items.filter((item) => item.key !== activeItem.key);
    const nextIndex = Math.min(Math.max(activeIndex, 0), next.length - 1);
    setItems(next);
    setActiveKey(next[nextIndex]?.key ?? null);
  };

  const submit = async () => {
    if (busyRef.current || !alive.current) {
      return;
    }
    if (!projectId) {
      setSubmitError(messageError('Select a project before you start a batch.'));
      return;
    }
    if (!workflowId || !version) {
      setSubmitError(
        messageError('Select a workflow and version before you start a batch.'),
      );
      return;
    }
    if (!workflow) {
      setSubmitError(
        messageError(
          workflowError
            ? 'Workflow inputs could not be loaded. Retry loading them before you start a batch.'
            : 'Wait for the workflow inputs to load before you start a batch.',
        ),
      );
      return;
    }
    if (items.length === 0) {
      setSubmitError(
        messageError('Add at least one item before you start a batch.'),
      );
      return;
    }

    const results = items.map((item, index) => {
      const inputs: Record<string, unknown> = {};
      const nextErrors: Record<string, string> = {};
      for (const input of workflow.inputs) {
        const inputModel = findInputModel(workflow, input.name);
        const draft =
          item.drafts[input.name] ?? createInputDraft(inputModel);
        const result = inputDraftToValue(workflow, input, draft);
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
          inputs[input.name] = result.value;
        }
      }
      return { item, index, inputs, errors: nextErrors };
    });

    const invalid = results.find(
      (result) => Object.keys(result.errors).length > 0,
    );
    if (invalid) {
      setItems(
        results.map((result) => ({
          ...result.item,
          errors: result.errors,
        })),
      );
      setActiveKey(invalid.item.key);
      setSubmitError(
        messageError(
          `Fix the input errors for item ${invalid.index + 1} before you start a batch.`,
        ),
      );
      return;
    }

    const request: BatchCreateRequest = {
      projectId,
      workflowId,
      version,
      items: results.map((result) => ({ inputs: result.inputs })),
      ...(provider.trim() ? { provider: provider.trim() } : {}),
      ...(model.trim() ? { model: model.trim() } : {}),
    };

    busyRef.current = true;
    setBusy(true);
    setSubmitError(null);
    setItems(
      results.map((result) => ({
        ...result.item,
        errors: {},
      })),
    );
    try {
      const created = await api.createBatch(request);
      if (!alive.current) {
        return;
      }
      navigate(`/batches/${encodeURIComponent(created.batchId)}`);
    } catch (cause) {
      if (alive.current) {
        setSubmitError(errorState(cause, () => void submitRef.current()));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setBusy(false);
      }
    }
  };
  submitRef.current = () => void submit();

  return (
    <section
      className="card"
      aria-labelledby="batch-create-heading"
    >
      <div className="input-heading">
        <div>
          <h2 id="batch-create-heading" ref={headingRef} tabIndex={-1}>
            Start a batch
          </h2>
          <p className="muted small">
            One workflow package and version. Each item starts one child run.
          </p>
        </div>
        <div className="actions">
          <button type="button" onClick={onClose} disabled={busy}>
            Close
          </button>
        </div>
      </div>

      {submitError !== null && <ErrorNotice error={submitError} />}
      {workflowsError !== null && <ErrorNotice error={workflowsError} />}

      <form
        aria-label="Start a batch"
        aria-busy={busy}
        noValidate
        onSubmit={(event) => {
          event.preventDefault();
          void submit();
        }}
      >
        <label className="field">
          <span>Batch project</span>
          <select
            value={projectId}
            disabled={busy || projectsLoading || projects.length === 0}
            onChange={(event) => {
              setProjectId(event.target.value);
            }}
          >
            <option value="">
              {projectsLoading
                ? 'Loading projects…'
                : projects.length === 0
                  ? 'No active projects'
                  : 'Select a project'}
            </option>
            {projects.map((project) => (
              <option key={project.projectId} value={project.projectId}>
                {project.name}
              </option>
            ))}
          </select>
        </label>
        {!projectsLoading && projects.length === 0 && (
          <p className="muted small">
            No active projects. <Link to="/projects">Create one</Link> before
            you start a batch.
          </p>
        )}

        <label className="field">
          <span>Workflow package</span>
          <select
            value={workflowId}
            disabled={busy || workflowsLoading || workflowIds.length === 0}
            onChange={(event) => {
              setWorkflowId(event.target.value);
              setVersion('');
            }}
          >
            <option value="">
              {workflowsLoading
                ? 'Loading workflows…'
                : workflowIds.length === 0
                  ? 'No workflows available'
                  : 'Select a workflow'}
            </option>
            {workflowIds.map((id) => {
              const summary = packages.find((item) => item.id === id);
              return (
                <option key={id} value={id}>
                  {summary ? `${summary.name} (${id})` : id}
                </option>
              );
            })}
          </select>
        </label>

        <label className="field">
          <span>Version</span>
          <select
            value={version}
            disabled={busy || !workflowId || versions.length === 0}
            onChange={(event) => {
              setVersion(event.target.value);
            }}
          >
            <option value="">
              {!workflowId
                ? 'Select a workflow first'
                : versions.length === 0
                  ? 'No versions available'
                  : 'Select a version'}
            </option>
            {versions.map((itemVersion) => (
              <option key={itemVersion} value={itemVersion}>
                {itemVersion}
              </option>
            ))}
          </select>
        </label>

        <label className="field">
          <span>Provider override</span>
          <input
            value={provider}
            disabled={busy}
            placeholder="Default provider"
            onChange={(event) => {
              setProvider(event.target.value);
            }}
          />
        </label>

        <label className="field">
          <span>Model override</span>
          <input
            value={model}
            disabled={busy}
            placeholder="Default model"
            onChange={(event) => {
              setModel(event.target.value);
            }}
          />
        </label>

        {workflowLoading && <LoadingState label="Loading workflow inputs…" />}
        {workflowError !== null && <ErrorNotice error={workflowError} />}

        {workflow && (
          <div
            className="batch-items"
            role="group"
            aria-labelledby="batch-items-heading"
          >
            <h3 id="batch-items-heading">Batch items</h3>
            <p className="muted small">
              Add one item per child run. The batch holds at most{' '}
              {MAX_BATCH_ITEMS} items.
            </p>
            <div className="actions" role="group" aria-label="Batch item controls">
              {items.map((item, index) => (
                <button
                  key={item.key}
                  type="button"
                  aria-pressed={item.key === activeItem?.key}
                  disabled={busy}
                  onClick={() => setActiveKey(item.key)}
                >
                  Item {index + 1}
                </button>
              ))}
              <BusyButton
                disabled={busy || items.length >= MAX_BATCH_ITEMS}
                onClick={addItem}
              >
                Add item
              </BusyButton>
              <BusyButton
                disabled={busy || items.length <= 1}
                onClick={removeActiveItem}
              >
                Remove item {activeIndex + 1}
              </BusyButton>
            </div>

            {activeItem && (
              <>
                <h3>Item {activeIndex + 1} inputs</h3>
                {workflow.inputs.length === 0 ? (
                  <p className="muted">
                    This workflow takes no inputs. Each item starts one child
                    run with no inputs.
                  </p>
                ) : (
                  <div className="inputs">
                    {workflow.inputs.map((input) => {
                      const inputModel = findInputModel(
                        workflow,
                        input.name,
                      );
                      const draft =
                        activeItem.drafts[input.name] ??
                        createInputDraft(inputModel);
                      return (
                        <WorkflowInputEditor
                          key={input.name}
                          input={input}
                          model={inputModel}
                          draft={draft}
                          errors={errorsForInput(
                            activeItem.errors,
                            input.name,
                          )}
                          disabled={busy}
                          onDraftChange={(next) =>
                            updateDraft(input.name, next)
                          }
                          onErrorClear={() =>
                            clearInputErrors(input.name)
                          }
                          onSwitchToJson={() => switchToJson(input)}
                          onSwitchToForm={() => switchToForm(input)}
                        />
                      );
                    })}
                  </div>
                )}
              </>
            )}
          </div>
        )}

        <div className="actions">
          <BusyButton
            type="submit"
            className="primary"
            busy={busy}
            busyLabel="Starting batch…"
          >
            Start batch
          </BusyButton>
        </div>
      </form>
    </section>
  );
}
