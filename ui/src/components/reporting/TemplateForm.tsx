import type {
  ReportCatalogResponse,
  ReportTemplate,
} from '../../api/client';
import { BusyButton, ErrorNotice } from '../Feedback';
import { reportBlockLabels, reportStatusLabels } from '../../lib/reporting';

const pageFields = [
  ['marginTopMm', 'Top margin (mm)'],
  ['marginRightMm', 'Right margin (mm)'],
  ['marginBottomMm', 'Bottom margin (mm)'],
  ['marginLeftMm', 'Left margin (mm)'],
] as const;

const numeric = (value: string) => {
  const parsed = Number(value);
  return Number.isFinite(parsed) ? parsed : 0;
};

export function TemplateForm({
  draft,
  catalog,
  fontsText,
  readOnly,
  mode,
  sourceVersion,
  actionBusy,
  validation,
  onChange,
  onFontsTextChange,
  onSave,
  onCancelNewVersion,
}: {
  draft: ReportTemplate;
  catalog: ReportCatalogResponse;
  fontsText: string;
  readOnly: boolean;
  mode: 'selected' | 'newVersion';
  sourceVersion?: number;
  actionBusy: string | null;
  validation: string | null;
  onChange: (next: ReportTemplate) => void;
  onFontsTextChange: (value: string) => void;
  onSave: () => void;
  onCancelNewVersion: () => void;
}) {
  const heading =
    mode === 'newVersion'
      ? `New draft from ${draft.templateKey} v${sourceVersion}`
      : `Edit ${draft.templateKey} v${draft.version} (${reportStatusLabels[draft.status] ?? draft.status})`;
  const updatePage = (patch: Partial<ReportTemplate['page']>) =>
    onChange({ ...draft, page: { ...draft.page, ...patch } });
  return (
    <section className="card" aria-labelledby="template-editor-heading">
      <h3 id="template-editor-heading">{heading}</h3>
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
          <legend>Page layout</legend>
          <label className="field">
            <span>Page size</span>
            <select
              value={draft.page.pageSize}
              disabled={readOnly}
              onChange={(event) =>
                updatePage({ pageSize: event.target.value as 'a4' | 'letter' })
              }
            >
              <option value="a4">A4</option>
              <option value="letter">Letter</option>
            </select>
          </label>
          <label className="field">
            <span>Orientation</span>
            <select
              value={draft.page.orientation}
              disabled={readOnly}
              onChange={(event) =>
                updatePage({ orientation: event.target.value as 'portrait' | 'landscape' })
              }
            >
              <option value="portrait">Portrait</option>
              <option value="landscape">Landscape</option>
            </select>
          </label>
          {pageFields.map(([field, label]) => (
            <label className="field" key={field}>
              <span>{label}</span>
              <input
                type="number"
                min={0}
                max={50}
                step={1}
                value={draft.page[field]}
                disabled={readOnly}
                onChange={(event) => updatePage({ [field]: numeric(event.target.value) })}
              />
            </label>
          ))}
        </fieldset>
        <fieldset className="report-builder-group">
          <legend>Typography</legend>
          <label className="field">
            <span>Font families (comma separated, generic fallback last)</span>
            <input
              value={fontsText}
              disabled={readOnly}
              placeholder="Segoe UI, Arial, sans-serif"
              onChange={(event) => {
                const value = event.target.value;
                onFontsTextChange(value);
                onChange({
                  ...draft,
                  typography: {
                    ...draft.typography,
                    fontFamilies: value
                      .split(',')
                      .map((family) => family.trim())
                      .filter(Boolean),
                  },
                });
              }}
            />
          </label>
          <label className="field">
            <span>Base font size (pt)</span>
            <input
              type="number"
              min={6}
              max={48}
              step={0.5}
              value={draft.typography.baseFontSizePt}
              disabled={readOnly}
              onChange={(event) =>
                onChange({
                  ...draft,
                  typography: {
                    ...draft.typography,
                    baseFontSizePt: numeric(event.target.value),
                  },
                })
              }
            />
          </label>
          {['primary', 'accent', 'background'].map((token) => (
            <label className="field" key={token}>
              <span>{token} color</span>
              <input
                value={draft.typography.colors?.[token] ?? ''}
                disabled={readOnly}
                placeholder="#1F2937"
                onChange={(event) =>
                  onChange({
                    ...draft,
                    typography: {
                      ...draft.typography,
                      colors: {
                        ...(draft.typography.colors ?? {}),
                        [token]: event.target.value,
                      },
                    },
                  })
                }
              />
            </label>
          ))}
        </fieldset>
        <fieldset className="report-builder-group">
          <legend>Header, footer and logo</legend>
          <label className="field">
            <span>Header text (optional)</span>
            <input
              value={draft.headerText ?? ''}
              disabled={readOnly}
              onChange={(event) => onChange({ ...draft, headerText: event.target.value })}
            />
          </label>
          <label className="field">
            <span>Footer text (optional)</span>
            <input
              value={draft.footerText ?? ''}
              disabled={readOnly}
              onChange={(event) => onChange({ ...draft, footerText: event.target.value })}
            />
          </label>
          <label className="field">
            <span>Logo asset id (optional)</span>
            <input
              value={draft.logoAssetId ?? ''}
              disabled={readOnly}
              onChange={(event) => onChange({ ...draft, logoAssetId: event.target.value })}
            />
          </label>
        </fieldset>
        <fieldset className="report-builder-group">
          <legend>Allowed blocks</legend>
          <p className="muted small">
            Definitions pinned to this template can only use these block kinds.
          </p>
          {catalog.catalog.supportedBlocks.map((kind) => {
            const checked = draft.allowedBlocks.includes(kind);
            return (
              <label key={kind} className="inline-check">
                <input
                  type="checkbox"
                  checked={checked}
                  disabled={readOnly || (checked && draft.allowedBlocks.length === 1)}
                  onChange={(event) =>
                    onChange({
                      ...draft,
                      allowedBlocks: event.target.checked
                        ? [...draft.allowedBlocks, kind]
                        : draft.allowedBlocks.filter((item) => item !== kind),
                    })
                  }
                />
                <span>
                  {reportBlockLabels[kind] ?? kind} ({kind})
                </span>
              </label>
            );
          })}
        </fieldset>
        {validation && <ErrorNotice message={validation} title="Template validation" />}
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
