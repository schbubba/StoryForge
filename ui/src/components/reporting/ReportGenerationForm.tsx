import { useEffect, useRef, useState, type FormEvent } from 'react';
import {
  api,
  type ReportCatalogResponse,
  type ReportDefinition,
  type ReportDefinitionVersion,
  type ReportGeneration,
  type ReportGenerationRequest,
  type ReportPreviewRequest,
  type ReportPreviewResponse,
  type ReportTemplateVersion,
} from '../../api/client';
import {
  BusyButton,
  EmptyState,
  ErrorNotice,
  PermissionDenied,
  errorState,
  type ErrorState,
} from '../Feedback';
import { permissionRequiredText } from '../../lib/permissions';
import { useSessionPermissions } from '../../lib/sessionPermissions';
import {
  reportFormatLabels,
  reportFormatsFor,
  reportStatusLabels,
} from '../../lib/reporting';
import { ReportPreview } from './ReportPreview';

type Scope =
  | { kind: 'organization'; organizationId: string }
  | { kind: 'project'; projectId: string };

function definitionId(definition: ReportDefinition) {
  return `${definition.reportKey}:${definition.version}`;
}

function parameterValues(
  definition: ReportDefinition,
  values: Record<string, string>,
): { parameters: Record<string, string | null>; missing: string | null } {
  const parameters: Record<string, string | null> = {};
  for (const parameter of definition.parameters) {
    const value = (values[parameter.key] ?? '').trim();
    if (!value) {
      if (parameter.required) {
        return { parameters, missing: parameter.key };
      }
      if (parameter.defaultValue) {
        parameters[parameter.key] = parameter.defaultValue;
      }
      continue;
    }
    parameters[parameter.key] = value;
  }
  return { parameters, missing: null };
}

export function ReportGenerationForm({
  scope,
  definitions,
  templates,
  catalog,
  onStarted,
}: {
  scope: Scope;
  definitions: ReportDefinitionVersion[];
  templates: ReportTemplateVersion[];
  catalog: ReportCatalogResponse;
  onStarted?: (generation: ReportGeneration) => void;
}) {
  const { permissions, can } = useSessionPermissions();
  const canGenerate = can('reporting.generate', 'run');
  const published = definitions.filter(
    (record) => record.definition.status === 'published',
  );
  const [selectedId, setSelectedId] = useState('');
  const [format, setFormat] = useState('');
  const [parameters, setParameters] = useState<Record<string, string>>({});
  const [asOf, setAsOf] = useState('');
  const [timeZone, setTimeZone] = useState('UTC');
  const [locale, setLocale] = useState('en-US');
  const [preview, setPreview] = useState<ReportPreviewResponse | null>(null);
  const [previewBusy, setPreviewBusy] = useState(false);
  const [previewError, setPreviewError] = useState<ErrorState | null>(null);
  const [generateBusy, setGenerateBusy] = useState(false);
  const [generateError, setGenerateError] = useState<ErrorState | null>(null);
  const [generateStatus, setGenerateStatus] = useState<string | null>(null);
  const [validation, setValidation] = useState<string | null>(null);
  const alive = useRef(true);
  const submitGuard = useRef(false);

  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
    };
  }, []);

  const selected =
    published.find((record) => definitionId(record.definition) === selectedId)
      ?.definition ?? published[0]?.definition ?? null;
  const selectedKey = selected ? definitionId(selected) : '';
  const template = selected
    ? templates.find(
        (record) =>
          record.template.templateKey === selected.template.templateKey &&
          record.template.version === selected.template.version,
      )?.template ?? null
    : null;
  const formats = selected ? reportFormatsFor(catalog, selected) : [];
  const selectedFormat = formats.includes(format) ? format : formats[0] ?? '';

  useEffect(() => {
    setFormat('');
    setParameters({});
    setPreview(null);
    setPreviewError(null);
    setGenerateError(null);
    setGenerateStatus(null);
    setValidation(null);
  }, [selectedKey]);

  const requestBody = (
    definition: ReportDefinition,
  ): ReportPreviewRequest | null => {
    const values = parameterValues(definition, parameters);
    if (values.missing) {
      setValidation(
        `Enter a value for the required report parameter "${values.missing}".`,
      );
      return null;
    }
    setValidation(null);
    return {
      reportKey: definition.reportKey,
      definitionVersion: definition.version,
      templateKey: definition.template.templateKey,
      templateVersion: definition.template.version,
      parameters: values.parameters,
      asOf: asOf.trim() || null,
      timeZone: timeZone.trim() || 'UTC',
      locale: locale.trim() || 'en-US',
    };
  };

  const runPreview = async () => {
    if (!selected || !canGenerate || previewBusy) {
      return;
    }
    const body = requestBody(selected);
    if (!body) {
      return;
    }
    setPreviewBusy(true);
    setPreviewError(null);
    setGenerateStatus(null);
    try {
      const result =
        scope.kind === 'organization'
          ? await api.previewOrganizationReport(scope.organizationId, body)
          : await api.previewProjectReport(scope.projectId, body);
      if (alive.current) {
        setPreview(result);
      }
    } catch (cause) {
      if (alive.current) {
        setPreviewError(errorState(cause));
      }
    } finally {
      if (alive.current) {
        setPreviewBusy(false);
      }
    }
  };

  const startGeneration = async (event: FormEvent) => {
    event.preventDefault();
    if (!selected || !canGenerate || submitGuard.current || generateBusy) {
      return;
    }
    const body = requestBody(selected);
    if (!body) {
      return;
    }
    if (!selectedFormat) {
      setValidation('Choose a format supported by the report catalog.');
      return;
    }
    submitGuard.current = true;
    setGenerateBusy(true);
    setGenerateError(null);
    setGenerateStatus(null);
    try {
      const request: ReportGenerationRequest = {
        ...body,
        format: selectedFormat as ReportGenerationRequest['format'],
      };
      const result =
        scope.kind === 'organization'
          ? await api.requestOrganizationGeneration(scope.organizationId, request)
          : await api.requestProjectGeneration(scope.projectId, request);
      if (alive.current) {
        setGenerateStatus(
          `Generation ${result.generationId} queued (${result.format.toUpperCase()}).`,
        );
        onStarted?.(result);
      }
    } catch (cause) {
      if (alive.current) {
        setGenerateError(errorState(cause));
      }
    } finally {
      submitGuard.current = false;
      if (alive.current) {
        setGenerateBusy(false);
      }
    }
  };

  if (published.length === 0) {
    return (
      <EmptyState>
        No published report definitions are available for this scope yet.
      </EmptyState>
    );
  }

  return (
    <div className="report-generation-form">
      <form aria-busy={generateBusy} onSubmit={(event) => void startGeneration(event)}>
        <label className="field">
          <span>Published definition</span>
          <select
            value={selectedKey}
            onChange={(event) => setSelectedId(event.target.value)}
          >
            {published.map((record) => (
              <option
                key={definitionId(record.definition)}
                value={definitionId(record.definition)}
              >
                {record.definition.title} · {record.definition.reportKey} v
                {record.definition.version} (
                {reportStatusLabels[record.definition.status]})
              </option>
            ))}
          </select>
        </label>
        {selected && (
          <p className="muted small">
            Pinned template:{' '}
            {template ? template.title : selected.template.templateKey} ·{' '}
            {selected.template.templateKey} v{selected.template.version}
            {template
              ? ` (${reportStatusLabels[template.status] ?? template.status})`
              : ' (not found)'}
            . Definitions pin an exact template version.
          </p>
        )}
        <label className="field">
          <span>Format</span>
          <select
            value={selectedFormat}
            onChange={(event) => setFormat(event.target.value)}
            disabled={generateBusy || formats.length === 0}
          >
            {formats.map((value) => (
              <option key={value} value={value}>
                {reportFormatLabels[value] ?? value}
              </option>
            ))}
          </select>
        </label>
        {selected?.parameters.map((parameter) => (
          <label className="field" key={parameter.key}>
            <span>
              {parameter.key}
              {parameter.required ? ' (required)' : ''}
            </span>
            {parameter.allowedValues && parameter.allowedValues.length > 0 ? (
              <select
                value={parameters[parameter.key] ?? ''}
                onChange={(event) =>
                  setParameters((current) => ({
                    ...current,
                    [parameter.key]: event.target.value,
                  }))
                }
              >
                <option value="">—</option>
                {parameter.allowedValues.map((value) => (
                  <option key={value} value={value}>
                    {value}
                  </option>
                ))}
              </select>
            ) : (
              <input
                value={parameters[parameter.key] ?? ''}
                placeholder={parameter.defaultValue ?? ''}
                onChange={(event) =>
                  setParameters((current) => ({
                    ...current,
                    [parameter.key]: event.target.value,
                  }))
                }
              />
            )}
          </label>
        ))}
        <label className="field">
          <span>As of (optional)</span>
          <input
            value={asOf}
            placeholder="2026-12-25T09:00:00Z"
            onChange={(event) => setAsOf(event.target.value)}
          />
        </label>
        <label className="field">
          <span>Time zone</span>
          <input
            value={timeZone}
            onChange={(event) => setTimeZone(event.target.value)}
          />
        </label>
        <label className="field">
          <span>Locale</span>
          <input
            value={locale}
            onChange={(event) => setLocale(event.target.value)}
          />
        </label>
        {validation && (
          <ErrorNotice message={validation} title="Report validation" />
        )}
        {generateError && (
          <ErrorNotice title="Generation not started" error={generateError} />
        )}
        {generateStatus && (
          <p className="notice notice-success" role="status">
            {generateStatus}
          </p>
        )}
        {!canGenerate && (
          <PermissionDenied>
            {permissionRequiredText(
              'Previewing and generating reports',
              'reporting.generate',
              permissions,
            ) ?? 'Previewing and generating reports need the reporting.generate permission.'}
          </PermissionDenied>
        )}
        <div className="actions">
          <BusyButton
            busy={previewBusy}
            busyLabel="Loading preview…"
            disabled={!canGenerate || !selected || selectedFormat === ''}
            onClick={() => void runPreview()}
          >
            Preview allowed data
          </BusyButton>
          <BusyButton
            className="primary"
            type="submit"
            busy={generateBusy}
            busyLabel="Starting generation…"
            disabled={!canGenerate || !selected || !selectedFormat}
          >
            Start generation
          </BusyButton>
        </div>
      </form>
      <ReportPreview
        preview={preview}
        busy={previewBusy}
        error={previewError}
        title="Allowed data preview"
      />
    </div>
  );
}
