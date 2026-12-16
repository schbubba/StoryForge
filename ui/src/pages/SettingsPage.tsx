import { useEffect, useRef, useState } from 'react';
import { api, type Me, type OpenApiDocument } from '../api/client';
import { ApiTokensPanel } from '../components/ApiTokensPanel';
import { DeviceAccessPanel } from '../components/DeviceAccessPanel';
import {
  ErrorNotice,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { HostBackupsPanel } from '../components/HostBackupsPanel';
import { HostDiagnosticsPanel } from '../components/HostDiagnosticsPanel';
import { HostSettingsPanel } from '../components/HostSettingsPanel';
import { HostTlsPanel } from '../components/HostTlsPanel';
import { PageHeader } from '../components/PageHeader';
import { PasswordChange } from '../components/PasswordChange';
import { ProviderSettingsPanel } from '../components/ProviderSettingsPanel';
import { SettingsHostCard } from '../components/SettingsHostCard';
import { useHostStatus } from '../lib/useHostStatus';

export function SettingsPage() {
  const [document, setDocument] = useState<OpenApiDocument | null>(null);
  const [documentError, setDocumentError] = useState<ErrorState | null>(null);
  const [me, setMe] = useState<Me | null>(null);
  const host = useHostStatus({ full: true });
  const [loggingOut, setLoggingOut] = useState(false);
  const [devicesRefresh, setDevicesRefresh] = useState(0);
  const alive = useRef(true);

  const admin = me?.scopes.includes('admin') ?? false;
  const network = me?.mode === 'Network';

  const loadDocument = async () => {
    if (!alive.current) {
      return;
    }
    setDocumentError(null);
    try {
      const next = await api.openApiDocument();
      if (alive.current) {
        setDocument(next);
      }
    } catch (cause) {
      if (alive.current) {
        setDocumentError(errorState(cause, () => void loadDocument()));
      }
    }
  };

  useEffect(() => {
    alive.current = true;
    void loadDocument();

    api
      .me()
      .then((identity) => {
        if (alive.current) {
          setMe(identity);
        }
      })
      .catch(() => {
        // The login page owns an absent session; this page stays usable.
      });

    return () => {
      alive.current = false;
    };
  }, []);

  const logout = async () => {
    setLoggingOut(true);
    try {
      await api.logout();
    } finally {
      window.location.reload();
    }
  };

  return (
    <section className="page">
      <PageHeader
        title="Settings"
        description="This host, its settings, and its API."
      />

      {documentError !== null && <ErrorNotice error={documentError} />}

      <SettingsHostCard
        host={host}
        me={me}
        network={network}
        loggingOut={loggingOut}
        onSignOut={() => void logout()}
      />

      <HostSettingsPanel admin={admin} scopes={me?.scopes ?? null} />
      <ProviderSettingsPanel admin={admin} scopes={me?.scopes ?? null} />
      <HostTlsPanel admin={admin} scopes={me?.scopes ?? null} />
      <HostBackupsPanel admin={admin} scopes={me?.scopes ?? null} />
      <HostDiagnosticsPanel admin={admin} scopes={me?.scopes ?? null} />

      {network && admin && (
        <PasswordChange
          onChanged={() => setDevicesRefresh((current) => current + 1)}
        />
      )}
      {network && admin && <ApiTokensPanel />}

      {network && !admin && (
        <PermissionDenied>
          API token management, device pairing and device management need admin
          access. This session has:{' '}
          {me?.scopes.join(', ') ?? 'unknown scopes'}.
        </PermissionDenied>
      )}

      {network && admin && <DeviceAccessPanel refreshToken={devicesRefresh} />}

      {document?.info && (
        <section className="card">
          <h2>Application API</h2>
          <dl className="facts">
            <dt>Title</dt>
            <dd>{document.info.title}</dd>
            <dt>Version</dt>
            <dd>{document.info.version}</dd>
          </dl>
          {document.info.description && <p className="muted">{document.info.description}</p>}
        </section>
      )}

      <section className="card">
        <h2>Data</h2>
        <p className="muted">
          Runs, steps and approvals are stored by the host in its data directory.
          Host backups and diagnostics use the controls above. This page never
          shows secrets or absolute paths.
        </p>
      </section>
    </section>
  );
}
