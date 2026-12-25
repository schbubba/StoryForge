import { useEffect, useState } from 'react';
import {
  api,
  ApiError,
  type ReportProjectTemplateOverride,
  type ReportTemplateVersion,
} from '../../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  LoadingState,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../Feedback';
import { when } from '../../lib/format';
import { permissionRequiredText } from '../../lib/permissions';
import { useOrganization } from '../../lib/organizationContext';
import { useSessionPermissions } from '../../lib/sessionPermissions';
import { useAsyncLoad } from '../../lib/useAsyncLoad';
import { publishedTemplates } from '../../lib/reporting';
import { ReportGenerationForm } from './ReportGenerationForm';
import { ReportGenerationHistory } from './ReportGenerationHistory';

const templateValue = (templateKey: string, version: number) =>
  `${templateKey}:${version}`;

export function ProjectReportsPanel({
  projectId,
  projectOrganizationId,
}: {
  projectId: string;
  projectOrganizationId?: string | null;
}) {
  const organization = useOrganization();
  const { permissions, can } = useSessionPermissions();
  const canRead = can('reporting.read', 'read');
  const canManage = can('reporting.manage', 'admin');
  const organizationId =
    projectOrganizationId ?? organization.activeOrganizationId ?? '';
  const load = async () => {
    const ignoreUnavailable = <T,>(promise: Promise<T>, fallback: T) =>
      promise.catch((cause: unknown) => {
        if (cause instanceof ApiError && (cause.status === 403 || cause.status === 404)) {
          return fallback;
        }
        throw cause;
      });
    const [catalog, definitions, templates, override] = await Promise.all([
      api.projectReportCatalog(projectId),
      api.projectReportDefinitions(projectId),
      organizationId
        ? ignoreUnavailable(api.reportTemplates(organizationId), [])
        : Promise.resolve([] as ReportTemplateVersion[]),
      organizationId
        ? ignoreUnavailable<ReportProjectTemplateOverride | null>(
            api.projectTemplateOverride(organizationId, projectId),
            null,
          )
        : Promise.resolve(null),
    ]);
    return { catalog, definitions, templates, override };
  };
  const { data, error, busy, reload, setData } = useAsyncLoad(load, canRead);
  const [refreshToken, setRefreshToken] = useState(0);
  const [overrideSelection, setOverrideSelection] = useState('');
  const [overrideBusy, setOverrideBusy] = useState(false);
  const [overrideError, setOverrideError] = useState<ErrorState | null>(null);
  const [overrideStatus, setOverrideStatus] = useState<string | null>(null);
  const templates = data?.templates ?? [];
  const published = publishedTemplates(templates);
  const overrideKey = data?.override
    ? templateValue(data.override.templateKey, data.override.templateVersion)
    : '';

  useEffect(() => {
    if (overrideKey) {
      setOverrideSelection(overrideKey);
    } else if (published[0] && !overrideSelection) {
      setOverrideSelection(
        templateValue(
          published[0].template.templateKey,
          published[0].template.version,
        ),
      );
    }
  }, [overrideKey, overrideSelection, published]);

  const saveOverride = async () => {
    if (!organizationId || !overrideSelection || !canManage || overrideBusy) {
      return;
    }
    const [templateKey, versionText] = overrideSelection.split(':');
    setOverrideBusy(true);
    setOverrideError(null);
    setOverrideStatus(null);
    try {
      const saved = await api.saveProjectTemplateOverride(
        organizationId,
        projectId,
        { templateKey, templateVersion: Number(versionText) },
      );
      setData((current) => (current ? { ...current, override: saved } : current));
      setOverrideStatus(
        `Project template set to ${saved.templateKey} v${saved.templateVersion}.`,
      );
    } catch (cause) {
      setOverrideError(errorState(cause, reload));
    } finally {
      setOverrideBusy(false);
    }
  };

  if (!canRead) {
    return (
      <PermissionDenied>
        {permissionRequiredText(
          'Viewing project reports',
          'reporting.read',
          permissions,
        ) ?? 'Viewing project reports needs the reporting.read permission.'}
      </PermissionDenied>
    );
  }

  return (
    <div className="project-reports">
      {busy && data === null && (
        <LoadingState label="Loading project reporting…" />
      )}
      {error && (
        <ErrorNotice
          title="Could not load project reporting"
          error={error}
          onRetry={reload}
        />
      )}
      {data && (
        <>
          <section
            className="report-subsection"
            aria-labelledby="project-template-heading"
          >
            <h3 id="project-template-heading">Project template</h3>
            <p className="muted small">
              Record the published organization template this project prefers.
              Report definitions still pin the exact template version they use.
            </p>
            {!organizationId ? (
              <p className="muted">
                An active organization is needed to choose an organization
                template.
              </p>
            ) : published.length === 0 ? (
              <p className="muted small">
                No published organization templates are available to choose.
              </p>
            ) : (
              <>
                {data.override ? (
                  <p className="muted small">
                    Current override: {data.override.templateKey} v
                    {data.override.templateVersion} · updated{' '}
                    {when(data.override.updatedAt)}
                  </p>
                ) : (
                  <p className="muted small">
                    No project template override is saved.
                  </p>
                )}
                <label className="field">
                  <span>Published organization template</span>
                  <select
                    value={overrideSelection}
                    disabled={!canManage || overrideBusy}
                    onChange={(event) => {
                      setOverrideSelection(event.target.value);
                      setOverrideError(null);
                      setOverrideStatus(null);
                    }}
                  >
                    {published.map((record) => {
                      const value = templateValue(
                        record.template.templateKey,
                        record.template.version,
                      );
                      return (
                        <option key={value} value={value}>
                          {record.template.title} ·{' '}
                          {record.template.templateKey} v
                          {record.template.version}
                        </option>
                      );
                    })}
                  </select>
                </label>
                {overrideError && (
                  <ErrorNotice
                    title="Project template not saved"
                    error={overrideError}
                    onRetry={() => {
                      setOverrideError(null);
                      reload();
                    }}
                    retryLabel="Reload latest"
                  />
                )}
                {overrideStatus && (
                  <p className="notice notice-success" role="status">
                    {overrideStatus}
                  </p>
                )}
                {!canManage && (
                  <PermissionDenied>
                    {permissionRequiredText(
                      'Choosing a project template',
                      'reporting.manage',
                      permissions,
                    ) ?? 'Choosing a project template needs the reporting.manage permission.'}
                  </PermissionDenied>
                )}
                {canManage && (
                  <div className="actions">
                    <BusyButton
                      busy={overrideBusy}
                      busyLabel="Saving template…"
                      disabled={!overrideSelection}
                      onClick={() => void saveOverride()}
                    >
                      Save project template
                    </BusyButton>
                  </div>
                )}
              </>
            )}
          </section>
          <section
            className="report-subsection"
            aria-labelledby="project-generate-heading"
          >
            <h3 id="project-generate-heading">Preview and generate</h3>
            <p className="muted small">
              Choose a published project report definition. Preview shows
              bounded, redacted allowed data without creating a generation job.
              Generation jobs use authorized document download routes.
            </p>
            <ReportGenerationForm
              scope={{ kind: 'project', projectId }}
              definitions={data.definitions}
              templates={templates}
              catalog={data.catalog}
              onStarted={() => {
                setRefreshToken((value) => value + 1);
              }}
            />
          </section>
          <section
            className="report-subsection"
            aria-labelledby="project-generations-heading"
          >
            <h3 id="project-generations-heading">Generation history</h3>
            <ReportGenerationHistory
              scope={{ kind: 'project', projectId }}
              refreshToken={refreshToken}
            />
          </section>
        </>
      )}
      {data && data.definitions.length === 0 && !busy && (
        <EmptyState>
          No published project-scoped report definitions are available yet.
        </EmptyState>
      )}
    </div>
  );
}
