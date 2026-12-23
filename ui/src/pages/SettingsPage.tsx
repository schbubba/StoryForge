import { useEffect, useRef, useState } from 'react';
import { api, type OpenApiDocument } from '../api/client';
import { ApiTokensPanel } from '../components/ApiTokensPanel';
import { ConnectionsPanel } from '../components/ConnectionsPanel';
import { DeviceAccessPanel } from '../components/DeviceAccessPanel';
import { DiagnosticOccurrencesPanel } from '../components/DiagnosticOccurrencesPanel';
import {
  ErrorNotice,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../components/Feedback';
import { FullInstanceBackupsPanel } from '../components/FullInstanceBackupsPanel';
import { HostBackupsPanel } from '../components/HostBackupsPanel';
import { HostDiagnosticsPanel } from '../components/HostDiagnosticsPanel';
import { HostSettingsPanel } from '../components/HostSettingsPanel';
import { HostTlsPanel } from '../components/HostTlsPanel';
import { PageHeader } from '../components/PageHeader';
import { PasswordChange } from '../components/PasswordChange';
import { ProviderSettingsPanel } from '../components/ProviderSettingsPanel';
import { SectionNav } from '../components/SectionNav';
import { SettingsHostCard } from '../components/SettingsHostCard';
import { UserPreferencesPanel } from '../components/UserPreferencesPanel';
import { permissionRequiredText } from '../lib/permissions';
import {
  SessionPermissionsBoundary,
  useSessionPermissions,
} from '../lib/sessionPermissions';
import { useHostStatus } from '../lib/useHostStatus';

export function SettingsPage() {
  return (
    <SessionPermissionsBoundary>
      <SettingsPageContent />
    </SessionPermissionsBoundary>
  );
}

function SettingsPageContent() {
  const [document, setDocument] = useState<OpenApiDocument | null>(null);
  const [documentError, setDocumentError] = useState<ErrorState | null>(null);
  const { identity: me, scopes, permissions, can, selfService } =
    useSessionPermissions();
  const host = useHostStatus({ full: can('installation.read', 'read') });
  const [loggingOut, setLoggingOut] = useState(false);
  const [devicesRefresh, setDevicesRefresh] = useState(0);
  const alive = useRef(true);

  const installationAdmin = can('installation.manage', 'admin');
  const authAdmin = can('auth.manage', 'admin');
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

    return () => {
      alive.current = false;
    };
  }, []);

  const sections = [
    { id: 'settings-host', label: 'Host' },
    { id: 'host-settings-heading', label: 'Host settings' },
    { id: 'providers-heading', label: 'Providers' },
    { id: 'connections-heading', label: 'Connections' },
    { id: 'preferences-heading', label: 'Preferences' },
    { id: 'host-tls-heading', label: 'TLS and certificates' },
    { id: 'host-backups-heading', label: 'Partial host backups' },
    { id: 'full-instance-backups-heading', label: 'Full-instance backups' },
    { id: 'host-diagnostics-heading', label: 'Diagnostics' },
    { id: 'diagnostics-occurrences-heading', label: 'Errors and warnings' },
    ...(network && selfService
      ? [{ id: 'settings-password', label: 'Change password' }]
      : []),
    ...(network && authAdmin
      ? [
          { id: 'api-tokens-heading', label: 'API tokens' },
          { id: 'settings-devices', label: 'Device access' },
        ]
      : []),
    ...(document?.info
      ? [{ id: 'settings-api', label: 'Application API' }]
      : []),
    { id: 'settings-data', label: 'Data' },
  ];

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

      <SectionNav label="Settings sections" items={sections} />

      <SettingsHostCard
        host={host}
        me={me}
        network={network}
        loggingOut={loggingOut}
        onSignOut={() => void logout()}
      />

      <HostSettingsPanel />
      <ProviderSettingsPanel />
      <ConnectionsPanel />
      <UserPreferencesPanel />
      <HostTlsPanel />
      <HostBackupsPanel />
      <FullInstanceBackupsPanel />
      <HostDiagnosticsPanel />
      {installationAdmin && <DiagnosticOccurrencesPanel />}

      {network && selfService && (
        <PasswordChange
          onChanged={() => setDevicesRefresh((current) => current + 1)}
        />
      )}
      {network && authAdmin && <ApiTokensPanel />}

      {network && !authAdmin && (
        <PermissionDenied>
          {permissionRequiredText(
            'Managing API tokens and devices',
            'auth.manage',
            permissions,
          ) ?? (
            <>
              API token management, device pairing and device management need
              admin access. This session has:{' '}
              {scopes?.join(', ') ?? 'unknown scopes'}.
            </>
          )}
        </PermissionDenied>
      )}

      {network && authAdmin && (
        <DeviceAccessPanel refreshToken={devicesRefresh} />
      )}

      {document?.info && (
        <section className="card" aria-labelledby="settings-api">
          <h2 id="settings-api" tabIndex={-1}>
            Application API
          </h2>
          <dl className="facts">
            <dt>Title</dt>
            <dd>{document.info.title}</dd>
            <dt>Version</dt>
            <dd>{document.info.version}</dd>
          </dl>
          {document.info.description && <p className="muted">{document.info.description}</p>}
        </section>
      )}

      <section className="card" aria-labelledby="settings-data">
        <h2 id="settings-data" tabIndex={-1}>
          Data
        </h2>
        <p className="muted">
          Runs, steps and approvals are stored by the host in its data directory.
          Partial host backups and diagnostics use the controls above. This page never
          shows secrets or absolute paths.
        </p>
      </section>
    </section>
  );
}
