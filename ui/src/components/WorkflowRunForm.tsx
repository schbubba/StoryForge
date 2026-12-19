import { useEffect, useRef, useState, type ReactNode } from 'react';
import { Link, useNavigate } from 'react-router-dom';
import {
  api,
  type ProjectSummary,
  type WorkflowDetail,
} from '../api/client';
import {
  BusyButton,
  ErrorNotice,
  PermissionDenied,
  errorState,
  messageError,
  type ErrorState,
} from './Feedback';
import { hasPermission, permissionRequiredText } from '../lib/permissions';
import { WorkflowInputEditor } from './WorkflowInputEditor';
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

interface WorkflowRunFormProps {
  workflow: WorkflowDetail;
  projects: ProjectSummary[];
  projectId: string;
  uploadId: string | null;
  onProjectChange: (projectId: string) => void;
  onError: (error: ErrorState | null) => void;
  scopes?: string[] | null;
  permissions?: string[] | null;
  children?: ReactNode;
}

export function WorkflowRunForm({
  workflow,
  projects,
  projectId,
  uploadId,
  onProjectChange,
  onError,
  scopes = null,
  permissions = null,
  children,
}: WorkflowRunFormProps) {
  const navigate = useNavigate();
  const [drafts, setDrafts] = useState<Record<string, InputDraft>>(() =>
    Object.fromEntries(
      workflow.inputs.map((input) => [
        input.name,
        createInputDraft(findInputModel(workflow, input.name)),
      ]),
    ),
  );
  const [inputErrors, setInputErrors] = useState<Record<string, string>>({});
  const [busy, setBusy] = useState(false);
  const [uploadError, setUploadError] = useState<ErrorState | null>(null);
  const [uploadNotice, setUploadNotice] = useState<string | null>(null);
  const [uploadBusy, setUploadBusy] = useState<string | null>(null);
  const canStart =
    scopes === null ||
    hasPermission(permissions, scopes, 'workflow.execute', 'run');
  const alive = useRef(true);
  const busyRef = useRef(false);
  const idempotencyRef = useRef<{ signature: string; key: string } | null>(null);
  const formRef = useRef({ selected: workflow, projectId, drafts });
  formRef.current = { selected: workflow, projectId, drafts };
  const startRef = useRef<() => void>(() => {});

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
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
    if (!alive.current || !uploadId || !projectId) {
      return;
    }
    setUploadError(null);
    setUploadNotice(null);
    setUploadBusy(input.name);
    try {
      const kind = uploadInputKind(workflow, input.name);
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
      const mapped = objectFromUpload(workflow, input.name, text);
      if ('error' in mapped) {
        setUploadError(messageError(mapped.error));
        return;
      }
      const model = findInputModel(workflow, input.name);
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
    const draft = drafts[input.name];
    const model = findInputModel(workflow, input.name);
    if (!draft || draft.mode !== 'form' || !model) {
      return;
    }
    updateDraft(input.name, {
      mode: 'json',
      text: formDraftToJsonText(model, draft),
    });
  };

  const switchToForm = (input: WorkflowDetail['inputs'][number]) => {
    const draft = drafts[input.name];
    const model = findInputModel(workflow, input.name);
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

  const start = async () => {
    if (!canStart || busyRef.current) {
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
      onError(messageError('Select a project before you start a run.'));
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
      onError(null);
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
    onError(null);
    setInputErrors({});
    try {
      const run = await api.startRun(request, keyEntry.key);
      idempotencyRef.current = null;
      navigate(`/runs/${run.runId}`);
    } catch (cause) {
      if (alive.current) {
        const fieldErrors = serverInputErrors(
          errorMessage(cause),
          currentSelected,
        );
        if (Object.keys(fieldErrors).length > 0) {
          setInputErrors(fieldErrors);
        }
        onError(errorState(cause, () => startRef.current()));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setBusy(false);
      }
    }
  };
  startRef.current = () => void start();

  return (
    <>
      <label className="field">
        <span>Project</span>
        <select
          value={projectId}
          onChange={(event) => onProjectChange(event.target.value)}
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
      {workflow.inputs.length === 0 ? (
        <p className="muted">This package takes no inputs.</p>
      ) : (
        <div className="inputs">
          {workflow.inputs.map((input) => {
            const model = findInputModel(workflow, input.name);
            const draft = drafts[input.name] ?? createInputDraft(model);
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

      {children}

      {canStart ? (
        <BusyButton
          className="primary"
          busy={busy}
          busyLabel="Starting…"
          disabled={!projectId}
          onClick={() => void start()}
        >
          Start run
        </BusyButton>
      ) : (
        <PermissionDenied>
          {permissionRequiredText(
            'Starting a run',
            'workflow.execute',
            permissions,
          ) ?? 'Starting a run needs run access.'}
        </PermissionDenied>
      )}
    </>
  );
}
