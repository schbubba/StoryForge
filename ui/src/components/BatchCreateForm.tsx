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
import { BatchItemsEditor } from './BatchItemsEditor';
import {
  createItemDraft,
  validateBatchItem,
  type BatchItemDraft,
} from '../lib/batchCreate';

interface BatchCreateFormProps {
  projects: ProjectSummary[];
  projectsLoading: boolean;
  onClose: () => void;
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

    const results = items.map((item, index) => ({
      item,
      index,
      ...validateBatchItem(workflow, item),
    }));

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
          <BatchItemsEditor
            workflow={workflow}
            items={items}
            activeKey={activeKey}
            busy={busy}
            createKey={() => nextItemKey.current++}
            onItemsChange={setItems}
            onActiveKeyChange={setActiveKey}
          />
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
