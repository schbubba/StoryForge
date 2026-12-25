import type {
  ReportCatalogResponse,
  ReportDefinition,
  ReportTemplate,
  ReportTemplateVersion,
} from '../../api/client';
import { BusyButton, ErrorNotice } from '../Feedback';
import { reportFormatLabels, reportSensitivityLabels, reportStatusLabels } from '../../lib/reporting';
import { DefinitionBindings } from './DefinitionBindings';
import { DefinitionSections } from './DefinitionSections';

const templateRef = (id: string) => {
  const [templateKey, version] = id.split(':');
  return { templateKey, version: Number(version) };
};

export function DefinitionForm({
  draft,
  catalog,
  templatesPublished,
  pinnedTemplate,
  readOnly,
  mode,
  sourceVersion,
  actionBusy,
  validation,
  onChange,
  onSave,
  onCancelNewVersion,
}: {
  draft: ReportDefinition;
  catalog: ReportCatalogResponse;
  templatesPublished: ReportTemplateVersion[];
  pinnedTemplate: ReportTemplate | null;
  readOnly: boolean;
  mode: 'selected' | 'newVersion';
  sourceVersion?: number;
  actionBusy: string | null;
  validation: string | null;
  onChange: (next: ReportDefinition) => void;
  onSave: () => void;
  onCancelNewVersion: () => void;
}) {
  const heading =
    mode === 'newVersion'
      ? `New draft from ${draft.reportKey} v${sourceVersion}`
      : `Edit ${draft.reportKey} v${draft.version} (${reportStatusLabels[draft.status] ?? draft.status})`;
  return (
    <section className="card" aria-labelledby="definition-editor-heading">
      <h3 id="definition-editor-heading">{heading}</h3>
      <form
        className="report-builder-form"
        aria-busy={actionBusy !== null}
        onSubmit={(event) => {
          event.preventDefault();
          onSave();
        }}
      >
        <label className="field">
          <span>Title</span>
          <input
            value={draft.title}
            disabled={readOnly}
            onChange={(event) => onChange({ ...draft, title: event.target.value })}
          />
        </label>
        <fieldset className="report-builder-group">
          <legend>Formats</legend>
          {catalog.formats.map((format) => (
            <label key={format} className="inline-check">
              <input
                type="checkbox"
                checked={draft.formats.includes(format)}
                disabled={readOnly}
                onChange={(event) =>
                  onChange({
                    ...draft,
                    formats: event.target.checked
                      ? [...draft.formats, format]
                      : draft.formats.filter((item) => item !== format),
                  })
                }
              />
              <span>{reportFormatLabels[format] ?? format}</span>
            </label>
          ))}
        </fieldset>
        <label className="field">
          <span>Pinned template version</span>
          <select
            value={`${draft.template.templateKey}:${draft.template.version}`}
            disabled={readOnly}
            onChange={(event) => {
              const reference = templateRef(event.target.value);
              onChange({
                ...draft,
                template: {
                  templateKey: reference.templateKey,
                  version: reference.version,
                },
              });
            }}
          >
            {!pinnedTemplate && (
              <option value={`${draft.template.templateKey}:${draft.template.version}`}>
                {draft.template.templateKey} v{draft.template.version} (not found)
              </option>
            )}
            {templatesPublished.map((record) => {
              const id = `${record.template.templateKey}:${record.template.version}`;
              return (
                <option key={id} value={id}>
                  {record.template.title} · {record.template.templateKey} v
                  {record.template.version}
                </option>
              );
            })}
          </select>
        </label>
        {pinnedTemplate && (
          <p className="muted small">
            Template status: {reportStatusLabels[pinnedTemplate.status]} · allowed
            blocks: {pinnedTemplate.allowedBlocks.join(', ')}
          </p>
        )}
        <label className="field">
          <span>Definition sensitivity</span>
          <select
            value={draft.sensitivity ?? 'internal'}
            disabled={readOnly}
            onChange={(event) => onChange({ ...draft, sensitivity: event.target.value })}
          >
            {Object.entries(reportSensitivityLabels).map(([value, label]) => (
              <option key={value} value={value}>
                {label}
              </option>
            ))}
          </select>
        </label>
        <label className="field">
          <span>Review policy</span>
          <select
            value={draft.reviewPolicy ?? 'none'}
            disabled={readOnly}
            onChange={(event) => onChange({ ...draft, reviewPolicy: event.target.value })}
          >
            <option value="none">None</option>
            <option value="artifact_review_required">Artifact review required</option>
          </select>
        </label>
        <DefinitionBindings
          draft={draft}
          catalog={catalog}
          disabled={readOnly}
          onChange={onChange}
        />
        <DefinitionSections
          draft={draft}
          catalog={catalog}
          allowedBlocks={pinnedTemplate?.allowedBlocks ?? null}
          disabled={readOnly}
          onChange={onChange}
        />
        {validation && <ErrorNotice message={validation} title="Definition validation" />}
        {!readOnly && (
          <div className="actions">
            <BusyButton
              className="primary"
              type="submit"
              busy={actionBusy === 'save'}
              busyLabel="Saving…"
            >
              {mode === 'newVersion' ? 'Save new draft version' : 'Save draft'}
            </BusyButton>
            {mode === 'newVersion' && (
              <button type="button" onClick={onCancelNewVersion}>
                Cancel new version
              </button>
            )}
          </div>
        )}
      </form>
    </section>
  );
}
