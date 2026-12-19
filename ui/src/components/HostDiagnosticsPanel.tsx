import { useRef, useState } from 'react';
import { api, type DiagnosticsBundle } from '../api/client';
import { saveTextFile } from '../lib/download';
import { formatBytes, when } from '../lib/format';
import { adminPermissionText } from '../lib/hostOperations';
import { useSessionPermissions } from '../lib/sessionPermissions';
import { useAlive } from '../lib/useAsyncLoad';
import {
  BusyButton,
  ErrorNotice,
  errorState,
  type ErrorState,
} from './Feedback';

export function HostDiagnosticsPanel() {
  const { scopes, permissions, can } = useSessionPermissions();
  const admin = can('installation.manage', 'admin');
  const alive = useAlive();
  const busyRef = useRef(false);
  const [bundle, setBundle] = useState<DiagnosticsBundle | null>(null);
  const [busyKey, setBusyKey] = useState<string | null>(null);
  const [createError, setCreateError] = useState<ErrorState | null>(null);
  const [downloadError, setDownloadError] = useState<ErrorState | null>(null);
  const [created, setCreated] = useState<string | null>(null);
  const [downloaded, setDownloaded] = useState<string | null>(null);

  const createBundle = async () => {
    if (busyRef.current || !alive.current) {
      return;
    }
    busyRef.current = true;
    setBusyKey('create');
    setCreateError(null);
    setDownloadError(null);
    setCreated(null);
    setDownloaded(null);
    try {
      const next = await api.createDiagnosticsBundle();
      if (!alive.current) {
        return;
      }
      setBundle(next);
      setCreated('Diagnostics bundle created.');
    } catch (cause) {
      if (alive.current) {
        setCreateError(errorState(cause));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setBusyKey(null);
      }
    }
  };

  const downloadBundle = async () => {
    if (busyRef.current || !alive.current || bundle === null) {
      return;
    }
    busyRef.current = true;
    setBusyKey('download');
    setDownloadError(null);
    setDownloaded(null);
    try {
      const text = await api.downloadDiagnosticsBundle(bundle.bundleId);
      if (!alive.current) {
        return;
      }
      saveTextFile(`${bundle.bundleId}.json`, text, 'application/json');
      setDownloaded('Diagnostics bundle downloaded.');
    } catch (cause) {
      if (alive.current) {
        setDownloadError(errorState(cause));
      }
    } finally {
      busyRef.current = false;
      if (alive.current) {
        setBusyKey(null);
      }
    }
  };

  return (
    <section className="card" aria-labelledby="host-diagnostics-heading">
      <h2 id="host-diagnostics-heading" tabIndex={-1}>
        Diagnostics
      </h2>
      <p className="muted small">
        A diagnostics bundle contains versions, safe settings, logs and health
        details. The host removes secrets and absolute paths.
      </p>
      {!admin ? (
        <p className="muted small">
          {adminPermissionText(
            'Creating or downloading a diagnostics bundle',
            scopes,
            'installation.manage',
            permissions,
          )}
        </p>
      ) : (
        <>
          <div className="actions">
            <BusyButton
              className="primary"
              busy={busyKey === 'create'}
              busyLabel="Creating diagnostics bundle…"
              disabled={busyKey !== null}
              onClick={() => void createBundle()}
            >
              Create diagnostics bundle
            </BusyButton>
          </div>
          {createError !== null && (
            <ErrorNotice
              title="Diagnostics bundle not created"
              error={createError}
            />
          )}
          {created !== null && (
            <p className="notice notice-success" role="status">
              {created}
            </p>
          )}
          {bundle !== null && (
            <>
              <dl className="facts">
                <dt>Bundle</dt>
                <dd className="mono">{bundle.bundleId}</dd>
                <dt>Created</dt>
                <dd>{when(bundle.createdAt)}</dd>
                <dt>Size</dt>
                <dd>{formatBytes(bundle.sizeBytes)}</dd>
              </dl>
              {downloadError !== null && (
                <ErrorNotice
                  title="Diagnostics bundle not downloaded"
                  error={downloadError}
                />
              )}
              {downloaded !== null && (
                <p className="notice notice-success" role="status">
                  {downloaded}
                </p>
              )}
              <div className="actions">
                <BusyButton
                  busy={busyKey === 'download'}
                  busyLabel="Downloading diagnostics bundle…"
                  disabled={busyKey !== null}
                  onClick={() => void downloadBundle()}
                >
                  Download diagnostics bundle
                </BusyButton>
              </div>
            </>
          )}
        </>
      )}
    </section>
  );
}
