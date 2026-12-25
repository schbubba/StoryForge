import type {
  ReportCatalogResponse,
  ReportTemplateVersion,
} from '../../api/client';
import { BusyButton, ErrorNotice } from '../Feedback';
import { reportFormatLabels } from '../../lib/reporting';

export function DefinitionCreateForm({
  templatesPublished,
  catalog,
  newKey,
  newTitle,
  newScope,
  newTemplateId,
  newFormat,
  validation,
  busy,
  onKeyChange,
  onTitleChange,
  onScopeChange,
  onTemplateChange,
  onFormatChange,
  onCreate,
  onCancel,
}: {
  templatesPublished: ReportTemplateVersion[];
  catalog: ReportCatalogResponse;
  newKey: string;
  newTitle: string;
  newScope: 'organization' | 'project';
  newTemplateId: string;
  newFormat: string;
  validation: string | null;
  busy: boolean;
  onKeyChange: (value: string) => void;
  onTitleChange: (value: string) => void;
  onScopeChange: (value: 'organization' | 'project') => void;
  onTemplateChange: (value: string) => void;
  onFormatChange: (value: string) => void;
  onCreate: () => void;
  onCancel: () => void;
}) {
  return (
    <section className="card" aria-labelledby="create-definition-heading">
      <h3 id="create-definition-heading">New report definition</h3>
      <label className="field">
        <span>Report key</span>
        <input
          value={newKey}
          onChange={(event) => onKeyChange(event.target.value)}
          placeholder="project.status"
        />
      </label>
      <label className="field">
        <span>Title</span>
        <input value={newTitle} onChange={(event) => onTitleChange(event.target.value)} />
      </label>
      <label className="field">
        <span>Scope</span>
        <select
          value={newScope}
          onChange={(event) => onScopeChange(event.target.value as 'organization' | 'project')}
        >
          <option value="organization">Organization</option>
          <option value="project">Project</option>
        </select>
      </label>
      <label className="field">
        <span>Pinned template version</span>
        <select value={newTemplateId} onChange={(event) => onTemplateChange(event.target.value)}>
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
      <label className="field">
        <span>Format</span>
        <select value={newFormat} onChange={(event) => onFormatChange(event.target.value)}>
          {catalog.formats.map((format) => (
            <option key={format} value={format}>
              {reportFormatLabels[format] ?? format}
            </option>
          ))}
        </select>
      </label>
      {validation && <ErrorNotice message={validation} title="Definition validation" />}
      <div className="actions">
        <BusyButton className="primary" busy={busy} busyLabel="Creating draft…" onClick={onCreate}>
          Create draft
        </BusyButton>
        <button type="button" onClick={onCancel}>
          Cancel
        </button>
      </div>
    </section>
  );
}
