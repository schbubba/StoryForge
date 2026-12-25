import type {
  ReportBinding,
  ReportCatalogResponse,
  ReportDefinition,
} from '../../api/client';
import { findDataset } from '../../lib/reporting';

export function DefinitionBindings({
  draft,
  catalog,
  disabled,
  onChange,
}: {
  draft: ReportDefinition;
  catalog: ReportCatalogResponse;
  disabled: boolean;
  onChange: (next: ReportDefinition) => void;
}) {
  const datasets = catalog.catalog.datasets;

  const updateBinding = (index: number, patch: Partial<ReportBinding>) => {
    const current = draft.bindings[index];
    const providerChanged =
      patch.provider !== undefined && patch.provider !== current.provider;
    const bindings = draft.bindings.map((binding, position) =>
      position === index ? { ...binding, ...patch } : binding,
    );
    const sections = providerChanged
      ? draft.sections.map((section) =>
          section.bindingId === current.id
            ? { ...section, columns: null, metrics: null }
            : section,
        )
      : draft.sections;
    onChange({ ...draft, bindings, sections });
  };

  const addBinding = () => {
    if (datasets.length === 0) {
      return;
    }
    const used = new Set(draft.bindings.map((binding) => binding.id));
    let suffix = draft.bindings.length + 1;
    while (used.has(`binding_${suffix}`)) {
      suffix += 1;
    }
    const provider =
      datasets.find((dataset) => !draft.bindings.some((b) => b.provider === dataset.id)) ??
      datasets[0];
    onChange({
      ...draft,
      bindings: [
        ...draft.bindings,
        { id: `binding_${suffix}`, provider: provider.id, parameters: {} },
      ],
    });
  };

  const removeBinding = (index: number) => {
    const removed = draft.bindings[index];
    onChange({
      ...draft,
      bindings: draft.bindings.filter((_, current) => current !== index),
      sections: draft.sections.map((section) =>
        section.bindingId === removed.id
          ? { ...section, bindingId: null, columns: null, metrics: null }
          : section,
      ),
    });
  };

  return (
    <fieldset className="report-builder-group">
      <legend>Data bindings</legend>
      <p className="muted small">
        Bind catalog datasets to this definition. Sections reference these
        bindings by id. Preview and generation use only referenced fields and
        redact sensitive columns.
      </p>
      {draft.bindings.length === 0 && (
        <p className="muted">No data bindings yet.</p>
      )}
      {draft.bindings.map((binding, index) => {
        const dataset = findDataset(catalog.catalog, binding.provider);
        return (
          <div className="report-builder-row" key={binding.id}>
            <label className="field">
              <span>Binding id</span>
              <input value={binding.id} readOnly aria-readonly="true" />
            </label>
            <label className="field">
              <span>Catalog dataset</span>
              <select
                value={binding.provider}
                disabled={disabled}
                onChange={(event) =>
                  updateBinding(index, {
                    provider: event.target.value,
                    parameters: {},
                  })
                }
              >
                {!dataset && (
                  <option value={binding.provider}>
                    {binding.provider} (not in catalog)
                  </option>
                )}
                {datasets.map((option) => (
                  <option key={option.id} value={option.id}>
                    {option.label} ({option.id})
                  </option>
                ))}
              </select>
            </label>
            {dataset ? (
              <p className="muted small">
                {dataset.description} Row limit {dataset.defaultRowLimit} (max{' '}
                {dataset.maxRowLimit}). {dataset.fields.length} catalog fields,{' '}
                {dataset.fields.filter((field) => field.reportable).length}{' '}
                reportable.
              </p>
            ) : (
              <p className="notice notice-warning" role="status">
                This provider is not in the current catalog. Pick a catalog
                dataset before saving.
              </p>
            )}
            <button
              type="button"
              disabled={disabled}
              aria-label={`Remove binding ${binding.id}`}
              onClick={() => removeBinding(index)}
            >
              Remove binding
            </button>
          </div>
        );
      })}
      <div className="actions">
        <button
          type="button"
          disabled={disabled || datasets.length === 0}
          onClick={addBinding}
        >
          Add binding
        </button>
      </div>
    </fieldset>
  );
}
