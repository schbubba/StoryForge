import { useEffect, useRef, useState } from 'react';
import { api, ApiError, type ProjectDetail } from '../api/client';
import { hasPermission } from '../lib/permissions';
import {
  BusyButton,
  ErrorNotice,
  errorState,
  messageError,
  type ErrorState,
} from './Feedback';

interface ProjectEditFormProps {
  projectId: string;
  project: ProjectDetail;
  etag: string | null;
  scopes: string[] | null;
  permissions?: string[] | null;
  onProjectChange: (project: ProjectDetail, etag: string | null) => void;
  onReload: () => void;
}

export function ProjectEditForm({
  projectId,
  project,
  etag,
  scopes,
  permissions = null,
  onProjectChange,
  onReload,
}: ProjectEditFormProps) {
  const canEdit = hasPermission(permissions, scopes, 'project.update', 'run');
  const scopesLoaded = scopes !== null;
  const [name, setName] = useState(project.name);
  const [description, setDescription] = useState(project.description ?? '');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ErrorState | null>(null);
  const [conflict, setConflict] = useState(false);
  const [saved, setSaved] = useState(false);
  const [dirty, setDirty] = useState(false);
  const busyRef = useRef(false);
  const alive = useRef(true);
  const valuesRef = useRef({ name, description });
  valuesRef.current = { name, description };
  const versionKey = `${projectId}:${etag ?? project.updatedAt}`;
  const lastVersion = useRef(versionKey);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    if (lastVersion.current === versionKey) {
      return;
    }
    lastVersion.current = versionKey;
    setError(null);
    setConflict(false);
    if (!dirty) {
      setName(project.name);
      setDescription(project.description ?? '');
    }
  }, [versionKey, dirty, project.name, project.description]);

  if (!scopesLoaded || !canEdit) {
    return null;
  }

  const save = async () => {
    if (!alive.current || busyRef.current) {
      return;
    }
    const values = {
      name: valuesRef.current.name.trim(),
      description: valuesRef.current.description.trim(),
    };
    if (!values.name) {
      setSaved(false);
      setError(messageError('A project name is required.'));
      return;
    }

    busyRef.current = true;
    setBusy(true);
    setError(null);
    setConflict(false);
    setSaved(false);
    try {
      const result = await api.updateProject(
        projectId,
        { name: values.name, description: values.description },
        etag,
      );
      if (!alive.current) {
        return;
      }
      setName(result.project.name);
      setDescription(result.project.description ?? '');
      setDirty(false);
      onProjectChange(result.project, result.etag);
      setSaved(true);
    } catch (cause) {
      if (!alive.current) {
        return;
      }
      if (cause instanceof ApiError && cause.status === 412) {
        setDirty(false);
        setConflict(true);
        setError({
          message:
            'This project changed since you opened it. Reload the project before you save.',
          requestId: cause.requestId,
          retry: () => onReload(),
        });
        return;
      }
      setError(errorState(cause, () => void save()));
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setBusy(false);
      }
    }
  };

  return (
    <form
      className="project-edit"
      aria-busy={busy}
      onSubmit={(event) => {
        event.preventDefault();
        void save();
      }}
    >
      <h3>Project details</h3>
      {error !== null && (
        <ErrorNotice
          error={error}
          retryLabel={conflict ? 'Reload project' : undefined}
        />
      )}
      {saved && (
        <p className="notice notice-success" role="status">
          Project saved.
        </p>
      )}
      <label className="field">
        <span>Name</span>
        <input
          required
          maxLength={200}
          value={name}
          onChange={(event) => {
            setSaved(false);
            setDirty(true);
            setName(event.target.value);
          }}
        />
      </label>
      <label className="field">
        <span>Description</span>
        <textarea
          rows={3}
          maxLength={2000}
          value={description}
          onChange={(event) => {
            setSaved(false);
            setDirty(true);
            setDescription(event.target.value);
          }}
        />
      </label>
      <div className="actions">
        <BusyButton
          type="submit"
          className="primary"
          busy={busy}
          busyLabel="Saving…"
        >
          Save changes
        </BusyButton>
      </div>
    </form>
  );
}
