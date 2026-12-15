import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router-dom';
import { api, type ArtifactFamily, type UploadResult } from '../api/client';
import { hasScope } from '../api/session';
import { baseName, formatBytes } from '../lib/format';
import {
  ALLOWED_UPLOAD_TYPES_TEXT,
  DEFAULT_MAX_UPLOAD_BYTES,
  UPLOAD_ACCEPT,
  isAllowedUploadType,
  supportsRunInputs,
  uploadDownloadUrl,
  uploadRunInputsUrl,
} from '../lib/projectUploads';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  PermissionDenied,
  errorState,
  messageError,
  type ErrorState,
} from './Feedback';

interface ProjectUploadsProps {
  projectId: string;
  uploads: ArtifactFamily[];
  scopes: string[] | null;
  canUseInRuns: boolean;
  onUploaded: (result: UploadResult) => void;
}

function UploadActions({
  projectId,
  artifactId,
  fileName,
  mediaType,
  canUseInRuns,
}: {
  projectId: string;
  artifactId: string;
  fileName: string;
  mediaType: string;
  canUseInRuns: boolean;
}) {
  const supported = supportsRunInputs(mediaType, fileName);
  return (
    <div className="upload-actions">
      <div className="actions">
        <a href={uploadDownloadUrl(projectId, artifactId)} download={fileName}>
          Download
        </a>
        {canUseInRuns && supported && (
          <Link to={uploadRunInputsUrl(projectId, artifactId)}>Use in run inputs</Link>
        )}
      </div>
      {!canUseInRuns && (
        <p className="muted small">Restore the project to use files in runs.</p>
      )}
      {canUseInRuns && !supported && (
        <p className="muted small">
          Image files can be downloaded, but run inputs do not accept images yet.
        </p>
      )}
    </div>
  );
}

export function ProjectUploads({
  projectId,
  uploads,
  scopes,
  canUseInRuns,
  onUploaded,
}: ProjectUploadsProps) {
  const scopesLoaded = scopes !== null;
  const canUpload = hasScope(scopes, 'run');
  const [selectedFile, setSelectedFile] = useState<File | null>(null);
  const [maxUploadBytes, setMaxUploadBytes] = useState(DEFAULT_MAX_UPLOAD_BYTES);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<ErrorState | null>(null);
  const [success, setSuccess] = useState<UploadResult | null>(null);
  const busyRef = useRef(false);
  const alive = useRef(true);
  const fileRef = useRef<File | null>(null);
  const inputRef = useRef<HTMLInputElement>(null);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  useEffect(() => {
    if (!scopesLoaded || !canUpload) {
      return;
    }
    let active = true;
    api
      .hostSettings()
      .then((settings) => {
        if (
          active &&
          Number.isFinite(settings.maxUploadBytes) &&
          settings.maxUploadBytes > 0
        ) {
          setMaxUploadBytes(settings.maxUploadBytes);
        }
      })
      .catch(() => {
        // Keep the documented default when settings cannot be read.
      });
    return () => {
      active = false;
    };
  }, [canUpload, scopesLoaded]);

  const limitLabel =
    maxUploadBytes % (1024 * 1024) === 0
      ? `${maxUploadBytes / (1024 * 1024)} MiB`
      : formatBytes(maxUploadBytes);

  const upload = async () => {
    if (!alive.current || busyRef.current) {
      return;
    }
    const file = fileRef.current;
    if (!file) {
      setError(messageError('Choose a file to upload.'));
      return;
    }
    const displayName = baseName(file.name);
    if (!isAllowedUploadType(displayName)) {
      setError(
        messageError(
          `This file type is not supported. Use ${ALLOWED_UPLOAD_TYPES_TEXT}.`,
        ),
      );
      return;
    }
    if (file.size === 0) {
      setError(messageError('The file is empty.'));
      return;
    }
    if (file.size > maxUploadBytes) {
      setError(messageError(`This file is larger than ${limitLabel}.`));
      return;
    }

    busyRef.current = true;
    setBusy(true);
    setError(null);
    setSuccess(null);
    try {
      const result = await api.uploadProjectFile(projectId, file);
      if (!alive.current) {
        return;
      }
      setSelectedFile(null);
      fileRef.current = null;
      if (inputRef.current) {
        inputRef.current.value = '';
      }
      setSuccess(result);
      onUploaded(result);
    } catch (cause) {
      if (alive.current) {
        setError(errorState(cause, () => void upload()));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setBusy(false);
      }
    }
  };

  return (
    <div className="project-uploads">
      {scopesLoaded &&
        (canUpload ? (
          <>
            <form
              className="upload-form"
              aria-busy={busy}
              onSubmit={(event) => {
                event.preventDefault();
                void upload();
              }}
            >
              <label className="field">
                <span>Choose file</span>
                <input
                  ref={inputRef}
                  type="file"
                  disabled={busy}
                  accept={UPLOAD_ACCEPT}
                  onChange={(event) => {
                    const file = event.target.files?.[0] ?? null;
                    fileRef.current = file;
                    setSelectedFile(file);
                    setError(null);
                    setSuccess(null);
                  }}
                />
              </label>
              <p className="muted small">
                Allowed file types: {ALLOWED_UPLOAD_TYPES_TEXT}. Maximum size:{' '}
                {limitLabel}.
              </p>
              {selectedFile && (
                <p className="muted small" role="status">
                  Selected: {baseName(selectedFile.name)} ·{' '}
                  {selectedFile.type || 'unknown type'} ·{' '}
                  {formatBytes(selectedFile.size)}
                </p>
              )}
              {busy && selectedFile && (
                <p className="muted small" role="status">
                  Uploading {baseName(selectedFile.name)} ({formatBytes(selectedFile.size)})…
                </p>
              )}
              <div className="actions">
                <BusyButton
                  type="submit"
                  className="primary"
                  busy={busy}
                  busyLabel="Uploading…"
                  disabled={!selectedFile}
                >
                  Upload file
                </BusyButton>
              </div>
            </form>
            {error !== null && <ErrorNotice error={error} />}
            {success && (
              <div className="notice notice-success" role="status">
                <strong className="notice-title">
                  Uploaded {baseName(success.fileName)}
                </strong>
                <p>
                  {success.contentType} · {formatBytes(success.sizeBytes)} ·
                  Artifact <code>{success.artifactId}</code>
                </p>
                <UploadActions
                  projectId={projectId}
                  artifactId={success.artifactId}
                  fileName={baseName(success.fileName)}
                  mediaType={success.contentType}
                  canUseInRuns={canUseInRuns}
                />
              </div>
            )}
          </>
        ) : (
          <PermissionDenied>Uploading files needs run access.</PermissionDenied>
        ))}

      {uploads.length === 0 ? (
        <EmptyState>No files uploaded yet.</EmptyState>
      ) : (
        <ul className="upload-list">
          {uploads.map((family) => {
            const version = family.versions[0];
            if (!version) {
              return null;
            }
            const fileName = baseName(version.fileName ?? family.artifactId);
            return (
              <li key={family.artifactId} className="upload-item">
                <div className="upload-meta">
                  <strong>{fileName}</strong>
                  <span className="muted small">
                    {version.mediaType} · {formatBytes(version.byteLength)} ·
                    Artifact <code>{family.artifactId}</code>
                  </span>
                </div>
                <UploadActions
                  projectId={projectId}
                  artifactId={family.artifactId}
                  fileName={fileName}
                  mediaType={version.mediaType}
                  canUseInRuns={canUseInRuns}
                />
              </li>
            );
          })}
        </ul>
      )}
    </div>
  );
}
