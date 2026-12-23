import { request, requestText } from './http';
import type {
  DiagnosticsBundle,
  FullInstanceBackupOverview,
  HostBackup,
  HostBackupList,
  HostInfo,
  HostSettings,
  HostSettingsUpdateRequest,
  OpenApiDocument,
  Readiness,
  ReadinessSummary,
  TlsImportRequest,
  TlsStatus,
  UserPreferences,
  UserPreferencesUpdateRequest,
} from './types';

export const settingsApi = {
  info: () => request<HostInfo>('/api/info'),

  hostSettings: () => request<HostSettings>('/api/settings'),

  updateHostSettings: (settings: HostSettingsUpdateRequest) =>
    request<HostSettings>('/api/settings', {
      method: 'PATCH',
      body: JSON.stringify(settings),
    }),

  getUserPreferences: () =>
    request<UserPreferences>('/api/user/preferences'),

  updateUserPreferences: (preferences: UserPreferencesUpdateRequest) =>
    request<UserPreferences>('/api/user/preferences', {
      method: 'PATCH',
      body: JSON.stringify(preferences),
    }),

  listHostBackups: () =>
    request<HostBackupList>('/api/settings/backups'),

  createHostBackup: () =>
    request<HostBackup>('/api/settings/backups', { method: 'POST' }),

  listFullInstanceBackups: () =>
    request<FullInstanceBackupOverview>('/api/settings/full-instance-backups'),

  createDiagnosticsBundle: () =>
    request<DiagnosticsBundle>('/api/settings/diagnostics', {
      method: 'POST',
    }),

  downloadDiagnosticsBundle: (bundleId: string) =>
    requestText(
      `/api/settings/diagnostics/${encodeURIComponent(bundleId)}`,
    ),

  tlsStatus: () => request<TlsStatus>('/api/settings/tls'),

  downloadLocalCa: () => requestText('/api/settings/tls/ca'),

  generateHostCertificate: () =>
    request<TlsStatus>('/api/settings/tls/generate', { method: 'POST' }),

  importHostCertificate: (certificate: TlsImportRequest) =>
    request<TlsStatus>('/api/settings/tls/import', {
      method: 'POST',
      body: JSON.stringify(certificate),
    }),

  openApiDocument: () => request<OpenApiDocument>('/openapi.app.json'),

  readiness: () => request<Readiness>('/api/health/ready'),

  readinessSummary: () => request<ReadinessSummary>('/api/health/ready/summary'),
};
