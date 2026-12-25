import type {
  ReportCatalogResponse,
  ReportDefinition,
  ReportSection,
} from '../../api/client';
import {
  findDataset,
  reportBlockKindsFor,
  reportBlockLabels,
  reportFieldBlockedReason,
  reportSensitivityLabels,
} from '../../lib/reporting';

const bindingKinds = new Set(['table', 'key_value', 'metrics', 'chart']);
const fieldKinds = new Set(['table', 'key_value']);
const metricKinds = new Set(['metrics', 'chart']);

function blankSection(kind: string, bindingId: string | null): ReportSection {
  switch (kind) {
    case 'heading':
      return { kind, text: '' };
    case 'paragraph':
      return { kind, text: '' };
    case 'table':
    case 'key_value':
      return { kind, title: '', bindingId, columns: [] };
    case 'metrics':
      return { kind, title: '', bindingId, metrics: [] };
    case 'chart':
      return { kind, title: '', bindingId, metrics: [], chartKind: 'bar' };
    case 'image':
      return { kind, asset: '', altText: '' };
    case 'lineage':
      return { kind, title: 'Source lineage' };
    default:
      return { kind };
  }
}

export function DefinitionSections({
  draft,
  catalog,
  allowedBlocks,
  disabled,
  onChange,
}: {
  draft: ReportDefinition;
  catalog: ReportCatalogResponse;
  allowedBlocks: string[] | null;
  disabled: boolean;
  onChange: (next: ReportDefinition) => void;
}) {
  const bindings = draft.bindings;
  const template = allowedBlocks ? { allowedBlocks } : null;
  const supported = reportBlockKindsFor(catalog, template);
  const availableKinds = supported.filter(
    (kind) => !bindingKinds.has(kind) || bindings.length > 0,
  );
  const limit = catalog.catalog.limits?.maxSections;

  const updateSection = (index: number, patch: Partial<ReportSection>) => {
    onChange({
      ...draft,
      sections: draft.sections.map((section, current) =>
        current === index ? { ...section, ...patch } : section,
      ),
    });
  };

  const changeKind = (index: number, kind: string) => {
    const firstBinding = bindings[0]?.id ?? null;
    onChange({
      ...draft,
      sections: draft.sections.map((section, current) =>
        current === index ? blankSection(kind, firstBinding) : section,
      ),
    });
  };

  const moveSection = (index: number, delta: number) => {
    const target = index + delta;
    if (target < 0 || target >= draft.sections.length) {
      return;
    }
    const sections = [...draft.sections];
    [sections[index], sections[target]] = [sections[target], sections[index]];
    onChange({ ...draft, sections });
  };

  const removeSection = (index: number) => {
    onChange({
      ...draft,
      sections: draft.sections.filter((_, current) => current !== index),
    });
  };

  const addSection = () => {
    const kind = availableKinds[0] ?? 'heading';
    onChange({
      ...draft,
      sections: [
        ...draft.sections,
        blankSection(kind, bindings[0]?.id ?? null),
      ],
    });
  };

  return (
    <fieldset className="report-builder-group">
      <legend>Report blocks</legend>
      <p className="muted small">
        Block kinds come from the report catalog and are limited by the pinned
        template's allowed blocks. Field choices come from the binding's
        catalog dataset and follow the field policy and definition sensitivity.
      </p>
      {draft.sections.length === 0 && (
        <p className="muted">No report blocks yet. Add at least one block.</p>
      )}
      {draft.sections.map((section, index) => {
        const binding = section.bindingId
          ? bindings.find((item) => item.id === section.bindingId) ?? null
          : null;
        const dataset =
          binding && catalog.catalog
            ? findDataset(catalog.catalog, binding.provider)
            : null;
        const kindAllowed =
          supported.includes(section.kind) &&
          (!template || template.allowedBlocks.includes(section.kind));
        const selectedFields =
          fieldKinds.has(section.kind)
            ? section.columns ?? []
            : metricKinds.has(section.kind)
              ? section.metrics ?? []
              : [];
        const toggleField = (name: string, checked: boolean) => {
          const next = checked
            ? [...selectedFields, name]
            : selectedFields.filter((field) => field !== name);
          if (fieldKinds.has(section.kind)) {
            updateSection(index, { columns: next });
          } else {
            updateSection(index, { metrics: next });
          }
        };
        return (
          <div className="card report-builder-section" key={index}>
            <div className="report-builder-section-header">
              <h4>Block {index + 1}</h4>
              <div className="actions">
                <button
                  type="button"
                  disabled={disabled || index === 0}
                  aria-label={`Move up block ${index + 1}`}
                  onClick={() => moveSection(index, -1)}
                >
                  Move up
                </button>
                <button
                  type="button"
                  disabled={disabled || index === draft.sections.length - 1}
                  aria-label={`Move down block ${index + 1}`}
                  onClick={() => moveSection(index, 1)}
                >
                  Move down
                </button>
                <button
                  type="button"
                  disabled={disabled || draft.sections.length <= 1}
                  aria-label={`Remove block ${index + 1}`}
                  onClick={() => removeSection(index)}
                >
                  Remove block
                </button>
              </div>
            </div>
            <label className="field">
              <span>Block kind</span>
              <select
                value={section.kind}
                disabled={disabled}
                onChange={(event) => changeKind(index, event.target.value)}
              >
                {!availableKinds.includes(section.kind) && (
                  <option value={section.kind}>
                    {reportBlockLabels[section.kind] ?? section.kind} (not
                    allowed here)
                  </option>
                )}
                {availableKinds.map((kind) => (
                  <option key={kind} value={kind}>
                    {reportBlockLabels[kind] ?? kind}
                  </option>
                ))}
              </select>
            </label>
            {!kindAllowed && (
              <p className="notice notice-warning" role="status">
                The pinned template or catalog does not allow the block kind "
                {section.kind}". Pick another kind or change the template.
              </p>
            )}
            {(section.kind === 'heading' || section.kind === 'paragraph') && (
              <label className="field">
                <span>
                  {section.kind === 'heading' ? 'Heading text' : 'Paragraph text'}
                </span>
                {section.kind === 'heading' ? (
                  <input
                    value={section.text ?? ''}
                    disabled={disabled}
                    onChange={(event) =>
                      updateSection(index, { text: event.target.value })
                    }
                  />
                ) : (
                  <textarea
                    rows={3}
                    value={section.text ?? ''}
                    disabled={disabled}
                    onChange={(event) =>
                      updateSection(index, { text: event.target.value })
                    }
                  />
                )}
              </label>
            )}
            {bindingKinds.has(section.kind) && (
              <>
                <label className="field">
                  <span>Block title</span>
                  <input
                    value={section.title ?? ''}
                    disabled={disabled}
                    onChange={(event) =>
                      updateSection(index, { title: event.target.value })
                    }
                  />
                </label>
                <label className="field">
                  <span>Binding</span>
                  <select
                    value={section.bindingId ?? ''}
                    disabled={disabled}
                    onChange={(event) =>
                      updateSection(index, {
                        bindingId: event.target.value || null,
                        ...(fieldKinds.has(section.kind)
                          ? { columns: [] }
                          : { metrics: [] }),
                      })
                    }
                  >
                    <option value="">Choose a binding</option>
                    {bindings.map((item) => (
                      <option key={item.id} value={item.id}>
                        {item.id} · {item.provider}
                      </option>
                    ))}
                  </select>
                </label>
                {!binding && (
                  <p className="notice notice-warning" role="status">
                    Choose a data binding for this block.
                  </p>
                )}
                {binding && !dataset && (
                  <p className="notice notice-warning" role="status">
                    Binding "{binding.id}" uses provider "{binding.provider}",
                    which is not in the catalog.
                  </p>
                )}
                {dataset && (
                  <div className="report-field-controls">
                    <p className="small">
                      {fieldKinds.has(section.kind)
                        ? 'Columns'
                        : 'Metrics'}{' '}
                      for {dataset.label}
                    </p>
                    <div className="report-field-list">
                      {dataset.fields.map((field) => {
                        const blocked = reportFieldBlockedReason(field, draft);
                        const checked = selectedFields.includes(field.name);
                        return (
                          <label
                            key={field.name}
                            className="inline-check"
                            title={
                              blocked ??
                              `${field.label} · ${reportSensitivityLabels[field.sensitivity] ?? field.sensitivity}`
                            }
                          >
                            <input
                              type="checkbox"
                              checked={checked}
                              disabled={disabled || (blocked !== null && !checked)}
                              onChange={(event) =>
                                toggleField(field.name, event.target.checked)
                              }
                            />
                            <span>
                              {field.label} ({field.name})
                              {blocked ? ` — ${blocked}` : ''}
                            </span>
                          </label>
                        );
                      })}
                    </div>
                  </div>
                )}
                {section.kind === 'chart' && (
                  <label className="field">
                    <span>Chart kind</span>
                    <select
                      value={section.chartKind ?? 'bar'}
                      disabled={disabled}
                      onChange={(event) =>
                        updateSection(index, { chartKind: event.target.value })
                      }
                    >
                      <option value="bar">Bar</option>
                      <option value="line">Line</option>
                    </select>
                  </label>
                )}
              </>
            )}
            {section.kind === 'image' && (
              <>
                <label className="field">
                  <span>Asset id</span>
                  <input
                    value={section.asset ?? ''}
                    disabled={disabled}
                    onChange={(event) =>
                      updateSection(index, { asset: event.target.value })
                    }
                  />
                </label>
                <label className="field">
                  <span>Alt text</span>
                  <input
                    value={section.altText ?? ''}
                    disabled={disabled}
                    onChange={(event) =>
                      updateSection(index, { altText: event.target.value })
                    }
                  />
                </label>
              </>
            )}
            {section.kind === 'lineage' && (
              <label className="field">
                <span>Lineage title</span>
                <input
                  value={section.title ?? ''}
                  disabled={disabled}
                  onChange={(event) =>
                    updateSection(index, { title: event.target.value })
                  }
                />
              </label>
            )}
            {section.kind === 'page_break' && (
              <p className="muted small">Inserts a page break.</p>
            )}
          </div>
        );
      })}
      <div className="actions">
        <button
          type="button"
          disabled={
            disabled ||
            availableKinds.length === 0 ||
            (limit !== undefined && draft.sections.length >= limit)
          }
          onClick={addSection}
        >
          Add block
        </button>
        {availableKinds.length === 0 && (
          <span className="muted small">
            No block kinds are available for this template and catalog.
          </span>
        )}
      </div>
    </fieldset>
  );
}
