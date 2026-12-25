import { useEffect, useState } from 'react';
import { api, type ReportBranding } from '../../api/client';
import {
  BusyButton,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../Feedback';
import { when } from '../../lib/format';
import { permissionRequiredText } from '../../lib/permissions';
import { useSessionPermissions } from '../../lib/sessionPermissions';
import { useAsyncLoad } from '../../lib/useAsyncLoad';

const colorTokens = ['primary', 'accent', 'background'] as const;

export function BrandingPanel({ organizationId }: { organizationId: string }) {
  const { permissions, can } = useSessionPermissions();
  const canRead = can('reporting.read', 'read');
  const canManage = can('reporting.manage', 'admin');
  const { data, error, busy, reload, setData } = useAsyncLoad(
    () => api.reportBranding(organizationId),
    canRead,
  );
  const [draft, setDraft] = useState<ReportBranding | null>(null);
  const [saveBusy, setSaveBusy] = useState(false);
  const [saveError, setSaveError] = useState<ErrorState | null>(null);
  const [saveStatus, setSaveStatus] = useState<string | null>(null);

  const loadedKey = data
    ? `${data.branding.organizationId}:${data.updatedAt ?? ''}:${JSON.stringify(data.branding)}`
    : '';

  useEffect(() => {
    setDraft(data ? (JSON.parse(JSON.stringify(data.branding)) as ReportBranding) : null);
  }, [loadedKey, data]);

  const save = async () => {
    if (!draft || !canManage || saveBusy) {
      return;
    }
    setSaveBusy(true);
    setSaveError(null);
    setSaveStatus(null);
    try {
      const saved = await api.saveReportBranding(organizationId, {
        ...draft,
        headerText: draft.headerText?.trim() || null,
        footerText: draft.footerText?.trim() || null,
      });
      setData(saved);
      setSaveStatus('Organization report branding saved.');
    } catch (cause) {
      setSaveError(errorState(cause, reload));
    } finally {
      setSaveBusy(false);
    }
  };

  if (!canRead) {
    return (
      <PermissionDenied>
        {permissionRequiredText(
          'Viewing report branding',
          'reporting.read',
          permissions,
        ) ?? 'Viewing report branding needs the reporting.read permission.'}
      </PermissionDenied>
    );
  }

  return (
    <div className="report-branding-panel">
      <div className="actions">
        <BusyButton
          busy={busy && data !== null}
          busyLabel="Refreshing…"
          onClick={reload}
        >
          Refresh branding
        </BusyButton>
      </div>
      {busy && data === null && (
        <LoadingState label="Loading report branding…" />
      )}
      {error && (
        <ErrorNotice
          title="Could not load report branding"
          error={error}
          onRetry={reload}
        />
      )}
      {data && (
        <p className="muted small">
          Default organization values for report headers, footers and colors.{' '}
          {data.updatedAt
            ? `Last saved ${when(data.updatedAt)}.`
            : 'Using defaults; not saved yet.'}
        </p>
      )}
      {draft && (
        <form
          className="report-builder-form"
          aria-busy={saveBusy}
          onSubmit={(event) => {
            event.preventDefault();
            void save();
          }}
        >
          {colorTokens.map((token) => (
            <label className="field" key={token}>
              <span>{token} color</span>
              <input
                value={draft.colors[token] ?? ''}
                disabled={!canManage}
                placeholder="#1F2937"
                onChange={(event) =>
                  setDraft({
                    ...draft,
                    colors: { ...draft.colors, [token]: event.target.value },
                  })
                }
              />
            </label>
          ))}
          <label className="field">
            <span>Header text (optional)</span>
            <input
              value={draft.headerText ?? ''}
              disabled={!canManage}
              onChange={(event) =>
                setDraft({ ...draft, headerText: event.target.value })
              }
            />
          </label>
          <label className="field">
            <span>Footer text (optional)</span>
            <input
              value={draft.footerText ?? ''}
              disabled={!canManage}
              onChange={(event) =>
                setDraft({ ...draft, footerText: event.target.value })
              }
            />
          </label>
          {draft.logo ? (
            <p className="muted small">
              Logo asset {draft.logo.assetId} ({draft.logo.mediaType},{' '}
              {draft.logo.byteLength} bytes) · alt text "{draft.logo.altText}".
              Templates pin the logo asset id.
            </p>
          ) : (
            <p className="muted small">No organization logo is configured.</p>
          )}
          {saveError && (
            <ErrorNotice
              title="Branding not saved"
              error={saveError}
              onRetry={() => {
                setSaveError(null);
                reload();
              }}
              retryLabel="Reload latest"
            />
          )}
          {saveStatus && (
            <p className="notice notice-success" role="status">
              {saveStatus}
            </p>
          )}
          {!canManage && (
            <PermissionDenied>
              {permissionRequiredText(
                'Saving report branding',
                'reporting.manage',
                permissions,
              ) ?? 'Saving report branding needs the reporting.manage permission.'}
            </PermissionDenied>
          )}
          {canManage && (
            <div className="actions">
              <BusyButton
                className="primary"
                type="submit"
                busy={saveBusy}
                busyLabel="Saving…"
              >
                Save branding
              </BusyButton>
            </div>
          )}
        </form>
      )}
    </div>
  );
}
