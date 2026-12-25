import type {
  ReportCatalog,
  ReportCatalogResponse,
  ReportDefinition,
  ReportDefinitionVersion,
  ReportTemplate,
  ReportTemplateVersion,
} from '../api/client';

export const REPORT_BLOCK_KINDS = [
  'heading',
  'paragraph',
  'key_value',
  'metrics',
  'table',
  'image',
  'page_break',
  'lineage',
  'chart',
] as const;

export const reportBlockLabels: Record<string, string> = {
  heading: 'Heading',
  paragraph: 'Paragraph',
  key_value: 'Key/value summary',
  metrics: 'Metrics',
  table: 'Table',
  image: 'Image',
  page_break: 'Page break',
  lineage: 'Lineage appendix',
  chart: 'Chart',
};

export const reportFormatLabels: Record<string, string> = {
  xlsx: 'XLSX spreadsheet',
  docx: 'DOCX document',
  pdf: 'PDF document',
};

export const reportStatusLabels: Record<string, string> = {
  draft: 'Draft',
  published: 'Published',
  archived: 'Archived',
};

export const reportGenerationStateLabels: Record<string, string> = {
  queued: 'Queued',
  running: 'Running',
  completed: 'Completed',
  failed: 'Failed',
  cancelled: 'Cancelled',
};

export const reportSensitivityLabels: Record<string, string> = {
  public: 'Public',
  internal: 'Internal',
  confidential: 'Confidential',
  restricted: 'Restricted',
};

export const reportBlockKindsFor = (
  catalog: ReportCatalogResponse,
  template?: { allowedBlocks: string[] } | null,
): string[] => {
  const supported = new Set(catalog.catalog.supportedBlocks);
  const allowed = template ? new Set(template.allowedBlocks) : null;
  return REPORT_BLOCK_KINDS.filter(
    (kind) => supported.has(kind) && (allowed === null || allowed.has(kind)),
  );
};

export const reportFormatsFor = (
  catalog: ReportCatalogResponse,
  definition?: ReportDefinition | null,
): string[] =>
  catalog.formats.filter(
    (format) => !definition || definition.formats.includes(format),
  );

export const reportFieldRank = (sensitivity: string) =>
  sensitivity === 'public'
    ? 0
    : sensitivity === 'internal'
      ? 1
      : sensitivity === 'confidential'
        ? 2
        : 3;

/** UI mirror of the provider-default field policy for catalog-driven editors. */
export const reportFieldBlockedReason = (
  field: { reportable: boolean; sensitivity: string },
  definition: ReportDefinition,
): string | null => {
  if (!field.reportable) {
    return 'not reportable';
  }
  if (field.sensitivity === 'restricted') {
    return 'restricted fields are never allowed';
  }
  if (
    field.sensitivity === 'confidential' &&
    (definition.fieldPolicy ?? 'provider-default') === 'provider-default'
  ) {
    return 'confidential fields need a different field policy';
  }
  const definitionSensitivity = definition.sensitivity ?? 'internal';
  if (
    reportFieldRank(field.sensitivity) >
    reportFieldRank(definitionSensitivity)
  ) {
    return `sensitivity is higher than the definition sensitivity (${definitionSensitivity})`;
  }
  return null;
};

export const findDataset = (catalog: ReportCatalog, providerId: string) =>
  catalog.datasets.find((dataset) => dataset.id === providerId) ?? null;

export const publishedTemplates = (
  records: ReportTemplateVersion[],
): ReportTemplateVersion[] =>
  records
    .filter((record) => record.template.status === 'published')
    .sort((a, b) => b.template.version - a.template.version);

export const publishedDefinitions = (
  records: ReportDefinitionVersion[],
): ReportDefinitionVersion[] =>
  records
    .filter((record) => record.definition.status === 'published')
    .sort((a, b) => b.definition.version - a.definition.version);

export const newReportDefinition = ({
  organizationId,
  reportKey,
  title,
  template,
  scopeKind,
  format,
}: {
  organizationId: string;
  reportKey: string;
  title: string;
  template: ReportTemplate;
  scopeKind: 'project' | 'organization';
  format: string;
}): ReportDefinition => ({
  schemaVersion: 'storyforge.report-definition/v1',
  organizationId,
  reportKey,
  version: 0,
  status: 'draft',
  title,
  scope: { kind: scopeKind },
  formats: [format],
  parameters: [],
  bindings: [],
  sections: [{ kind: 'heading', text: title }],
  template: { templateKey: template.templateKey, version: template.version },
  fieldPolicy: 'provider-default',
  sensitivity: 'internal',
  reviewPolicy: 'none',
});

export const newReportTemplate = ({
  organizationId,
  templateKey,
  title,
  allowedBlocks,
}: {
  organizationId: string;
  templateKey: string;
  title: string;
  allowedBlocks: string[];
}): ReportTemplate => ({
  schemaVersion: 'storyforge.report-template/v1',
  organizationId,
  templateKey,
  version: 0,
  status: 'draft',
  title,
  page: {
    pageSize: 'a4',
    orientation: 'portrait',
    marginTopMm: 18,
    marginRightMm: 18,
    marginBottomMm: 18,
    marginLeftMm: 18,
  },
  typography: {
    fontFamilies: ['Segoe UI', 'Arial', 'sans-serif'],
    baseFontSizePt: 10,
    colors: { primary: '#1F2937', accent: '#2563EB' },
  },
  headerText: null,
  footerText: null,
  logoAssetId: null,
  allowedBlocks,
});

export const isGenerationActive = (state: string) =>
  state === 'queued' || state === 'running';

export const generationErrorText = (code: string | null | undefined) => {
  if (!code) {
    return null;
  }
  const known: Record<string, string> = {
    'report.renderer.failed': 'The report renderer failed.',
    'report.renderer.unsupported-format':
      'The selected format is not supported by the configured renderer.',
    'report.renderer.unsupported-block':
      'The selected format cannot render one of the report blocks.',
    'report.generation.forbidden':
      'Your session cannot read or generate this report.',
    'report.limit.exceeded': 'The report exceeds an approved limit.',
    'report.version.not_found': 'The selected report version no longer exists.',
    'report.version.not_published':
      'The definition or template version is not published.',
    'report.snapshot.expired': 'The saved report snapshot has expired.',
    'report.source.not_found': 'A report source could not be found.',
  };
  return known[code] ?? 'The report generation failed.';
};

export const reportKeyDraft = (records: ReportDefinitionVersion[]) => {
  const byKey = new Map<string, ReportDefinitionVersion[]>();
  for (const record of records) {
    const list = byKey.get(record.definition.reportKey) ?? [];
    list.push(record);
    byKey.set(record.definition.reportKey, list);
  }
  return Array.from(byKey.entries())
    .map(([key, versions]) => ({
      key,
      versions: versions.sort(
        (a, b) => b.definition.version - a.definition.version,
      ),
    }))
    .sort((a, b) => a.key.localeCompare(b.key));
};

export const templateKeyDraft = (records: ReportTemplateVersion[]) => {
  const byKey = new Map<string, ReportTemplateVersion[]>();
  for (const record of records) {
    const list = byKey.get(record.template.templateKey) ?? [];
    list.push(record);
    byKey.set(record.template.templateKey, list);
  }
  return Array.from(byKey.entries())
    .map(([key, versions]) => ({
      key,
      versions: versions.sort((a, b) => b.template.version - a.template.version),
    }))
    .sort((a, b) => a.key.localeCompare(b.key));
};
