import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { Me } from '../../api/client';
import { reply } from '../../test/reply';
import { OrganizationProvider } from '../../lib/organizationContext';
import { SessionPermissionsProvider } from '../../lib/sessionPermissions';
import { ProjectReportsPanel } from './ProjectReportsPanel';

const permissions = [
  'reporting.read',
  'reporting.manage',
  'reporting.generate',
];

const identity = {
  mode: 'Local',
  actor: 'owner',
  scopes: ['read', 'run', 'approve', 'admin'],
  kind: 'owner',
  userId: 'u_owner',
  displayName: 'Owner',
  principalType: 'human',
  activeOrganizationId: 'org_1',
  permissions,
};

const orgIdentity = {
  ...identity,
  organizations: [
    {
      organizationId: 'org_1',
      name: 'Studio',
      status: 'active',
      isActive: true,
      roles: ['owner'],
      permissions,
      createdAt: '2026-12-19T00:00:00Z',
      updatedAt: '2026-12-19T00:00:00Z',
    },
  ],
} as unknown as Me;

const supportedBlocks = [
  'heading',
  'paragraph',
  'key_value',
  'metrics',
  'table',
  'image',
  'page_break',
  'lineage',
  'chart',
];

const catalog = {
  catalog: {
    datasets: [
      {
        id: 'project.metadata',
        label: 'Project metadata',
        description: 'Project metadata rows.',
        defaultRowLimit: 100,
        maxRowLimit: 500,
        fields: [
          {
            name: 'name',
            label: 'Name',
            valueType: 'text',
            sensitivity: 'internal',
            reportable: true,
          },
        ],
      },
    ],
    supportedBlocks,
    limits: {
      defaultRowLimit: 100,
      maxRowsPerTable: 500,
      maxSections: 20,
      maxSnapshotBytes: 1000000,
      maxOutputBytes: 1000000,
      maxAssets: 20,
      maxAssetBytes: 1000000,
      snapshotRetentionDays: 7,
      renderTimeoutSeconds: 30,
    },
  },
  formats: ['xlsx', 'docx'],
};

const template = {
  schemaVersion: 'storyforge.report-template/v1',
  organizationId: 'org_1',
  templateKey: 'project.standard',
  version: 1,
  status: 'published',
  title: 'Standard project template',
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
    colors: { primary: '#1F2937', accent: '#2563EB', background: '#FFFFFF' },
  },
  headerText: null,
  footerText: null,
  logoAssetId: null,
  allowedBlocks: supportedBlocks,
};

const templateRecord = {
  template,
  createdAt: '2026-12-20T00:00:00Z',
  updatedAt: '2026-12-20T00:00:00Z',
  publishedAt: '2026-12-20T00:00:00Z',
  archivedAt: null,
};

const definitionRecord = {
  definition: {
    schemaVersion: 'storyforge.report-definition/v1',
    organizationId: 'org_1',
    reportKey: 'project.status',
    version: 1,
    status: 'published',
    title: 'Project status',
    scope: { kind: 'project' },
    formats: ['xlsx', 'docx'],
    parameters: [],
    bindings: [{ id: 'project', provider: 'project.metadata', parameters: {} }],
    sections: [
      { kind: 'heading', text: 'Project status' },
      { kind: 'table', title: 'Project', bindingId: 'project', columns: ['name'] },
    ],
    template: { templateKey: 'project.standard', version: 1 },
    fieldPolicy: 'provider-default',
    sensitivity: 'internal',
    reviewPolicy: 'none',
  },
  createdAt: '2026-12-20T00:00:00Z',
  updatedAt: '2026-12-20T00:00:00Z',
  publishedAt: '2026-12-20T00:00:00Z',
  archivedAt: null,
};

function generation(
  generationId: string,
  overrides: Record<string, unknown> = {},
) {
  return {
    generationId,
    organizationId: 'org_1',
    projectId: 'project_1',
    reportKey: 'project.status',
    definitionVersion: 1,
    templateKey: 'project.standard',
    templateVersion: 1,
    format: 'xlsx',
    reviewPolicy: 'none',
    state: 'completed',
    attempts: 1,
    maxAttempts: 3,
    errorCode: null,
    cancellationRequested: false,
    rendererId: 'xlsx.closedxml',
    rendererVersion: '1.0.0+closedxml.0.105.1',
    outputArtifactId: 'report_out',
    outputArtifactVersion: 1,
    outputSha256: 'a'.repeat(64),
    createdAt: '2026-12-25T00:00:00Z',
    updatedAt: '2026-12-25T00:00:00Z',
    startedAt: '2026-12-25T00:00:01Z',
    completedAt: '2026-12-25T00:00:02Z',
    terminalAt: '2026-12-25T00:00:02Z',
    snapshotExpiresAt: null,
    snapshotExpired: false,
    requestKind: 'generate',
    previousGenerationId: null,
    outputContentUrl:
      '/api/projects/project_1/reporting/generations/' +
      `${generationId}/download`,
    ...overrides,
  };
}

const completed = generation('gen_completed', {
  sources: [
    {
      sourceType: 'project',
      sourceId: 'project_1',
      sourceVersion: '1',
      sourceHash: 'lineagehash',
      bindingId: 'project',
      createdAt: '2026-12-25T00:00:01Z',
    },
  ],
});
const failed = generation('gen_failed', {
  state: 'failed',
  errorCode: 'report.renderer.failed',
  outputArtifactId: null,
  outputSha256: null,
  outputContentUrl: null,
  completedAt: null,
  terminalAt: '2026-12-25T01:00:00Z',
  updatedAt: '2026-12-25T01:00:00Z',
});

function renderPanel(session = identity) {
  return render(
    <OrganizationProvider identity={orgIdentity}>
      <SessionPermissionsProvider identity={session}>
        <ProjectReportsPanel projectId="project_1" projectOrganizationId="org_1" />
      </SessionPermissionsProvider>
    </OrganizationProvider>,
  );
}

afterEach(() => vi.unstubAllGlobals());

describe('ProjectReportsPanel', () => {
  it('denies access and skips reporting requests without reporting.read', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      if (String(input) === '/api/auth/me') {
        return Promise.resolve(reply({ ...identity, permissions: ['project.read'] }));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    renderPanel({ ...identity, permissions: ['project.read'] });
    expect(await screen.findByText('Permission required')).toBeInTheDocument();
    expect(
      screen.getByText('Viewing project reports needs the reporting.read permission.'),
    ).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(([input]) => String(input).includes('/reporting/')),
    ).toBe(false);
  });

  it('does not offer preview, generation or template controls to read-only sessions', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      if (url === '/api/projects/project_1/reporting/catalog') {
        return Promise.resolve(reply(catalog));
      }
      if (url === '/api/projects/project_1/reporting/definitions') {
        return Promise.resolve(reply([definitionRecord]));
      }
      if (url === '/api/organizations/org_1/reporting/templates') {
        return Promise.resolve(reply([templateRecord]));
      }
      if (url === '/api/organizations/org_1/reporting/projects/project_1/template') {
        return Promise.resolve(reply({ error: 'not found' }, 404));
      }
      if (
        url === '/api/projects/project_1/reporting/generations?limit=50' &&
        method === 'GET'
      ) {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    renderPanel({ ...identity, permissions: ['reporting.read'] });
    expect(
      await screen.findByRole('button', { name: 'Preview allowed data' }),
    ).toBeDisabled();
    expect(
      screen.getByRole('button', { name: 'Start generation' }),
    ).toBeDisabled();
    expect(
      screen.queryByRole('button', { name: 'Save project template' }),
    ).toBeNull();
    expect(
      screen.getAllByText(/needs the reporting\.(generate|manage) permission/).length,
    ).toBeGreaterThanOrEqual(1);
    expect(
      fetchMock.mock.calls.some(
        ([, init]) => init?.method && init.method !== 'GET',
      ),
    ).toBe(false);
  });

  it('previews redacted allowed data, generates, downloads, compares, and handles conflicts', async () => {
    const user = userEvent.setup();
    let generations: any[] = [completed, failed];
    let override: any = null;
    const calls: Array<{
      url: string;
      method: string;
      body?: string;
      headers?: HeadersInit;
    }> = [];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      calls.push({
        url,
        method,
        body: typeof init?.body === 'string' ? init.body : undefined,
        headers: init?.headers,
      });
      if (url === '/api/projects/project_1/reporting/catalog') {
        return Promise.resolve(reply(catalog));
      }
      if (url === '/api/projects/project_1/reporting/definitions') {
        return Promise.resolve(reply([definitionRecord]));
      }
      if (url === '/api/organizations/org_1/reporting/templates') {
        return Promise.resolve(reply([templateRecord]));
      }
      if (
        url === '/api/organizations/org_1/reporting/projects/project_1/template' &&
        method === 'GET'
      ) {
        return Promise.resolve(
          override ? reply(override) : reply({ error: 'not found' }, 404),
        );
      }
      if (
        url === '/api/organizations/org_1/reporting/projects/project_1/template' &&
        method === 'PUT'
      ) {
        const body = JSON.parse(String(init?.body));
        override = {
          organizationId: 'org_1',
          projectId: 'project_1',
          templateKey: body.templateKey,
          templateVersion: body.templateVersion,
          updatedAt: '2026-12-25T03:00:00Z',
        };
        return Promise.resolve(reply(override));
      }
      if (
        url === '/api/projects/project_1/reporting/generations?limit=50' &&
        method === 'GET'
      ) {
        return Promise.resolve(reply(generations));
      }
      if (
        url === '/api/projects/project_1/reporting/preview' &&
        method === 'POST'
      ) {
        return Promise.resolve(
          reply({
            reportKey: 'project.status',
            definitionVersion: 1,
            templateKey: 'project.standard',
            templateVersion: 1,
            scopeKind: 'project',
            projectId: 'project_1',
            asOf: '2026-12-25T00:00:00Z',
            timeZone: 'UTC',
            locale: 'en-US',
            sensitivity: 'internal',
            warnings: ['Preview rows were truncated at 25.'],
            datasets: [
              {
                bindingId: 'project',
                providerId: 'project.metadata',
                label: 'Project metadata',
                totalRowCount: 40,
                returnedRowCount: 1,
                truncated: true,
                previewLimit: 25,
                columns: [
                  {
                    name: 'name',
                    label: 'Name',
                    valueType: 'text',
                    sensitivity: 'internal',
                    redacted: false,
                  },
                  {
                    name: 'secret',
                    label: 'Secret',
                    valueType: 'text',
                    sensitivity: 'restricted',
                    redacted: true,
                  },
                ],
                rows: [['Project One', null]],
              },
            ],
          }),
        );
      }
      if (
        url === '/api/projects/project_1/reporting/generations' &&
        method === 'POST'
      ) {
        const job = generation('gen_new', {
          state: 'queued',
          attempts: 0,
          rendererId: null,
          rendererVersion: null,
          outputArtifactId: null,
          outputArtifactVersion: null,
          outputSha256: null,
          createdAt: '2026-12-25T02:00:00Z',
          updatedAt: '2026-12-25T02:00:00Z',
          startedAt: null,
          completedAt: null,
          terminalAt: null,
          outputContentUrl: null,
        });
        generations = [job, ...generations];
        return Promise.resolve(reply(job, 201));
      }
      const detailMatch = /^\/api\/projects\/project_1\/reporting\/generations\/([^/]+)$/.exec(
        url,
      );
      if (detailMatch && method === 'GET') {
        const job = generations.find(
          (item) => item.generationId === detailMatch[1],
        );
        return Promise.resolve(
          job ? reply(job) : reply({ error: 'not found' }, 404),
        );
      }
      if (
        url ===
        '/api/projects/project_1/reporting/generations/gen_completed/refresh' &&
        method === 'POST'
      ) {
        return Promise.resolve(
          reply(
            {
              code: 'report.generation.conflict',
              message: 'The generation changed before this request could be applied.',
            },
            409,
          ),
        );
      }
      if (
        url === '/api/projects/project_1/reporting/generations/gen_new/cancel' &&
        method === 'POST'
      ) {
        const job = generations.find((item) => item.generationId === 'gen_new');
        const cancelled = {
          ...job,
          state: 'cancelled',
          cancellationRequested: true,
        };
        generations = generations.map((item) =>
          item.generationId === 'gen_new' ? cancelled : item,
        );
        return Promise.resolve(reply(cancelled));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    renderPanel();

    expect(await screen.findByText('No project template override is saved.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Save project template' }));
    await waitFor(() =>
      expect(
        calls.some(
          (call) =>
            call.method === 'PUT' &&
            call.url ===
              '/api/organizations/org_1/reporting/projects/project_1/template',
        ),
      ).toBe(true),
    );
    const overridePut = calls.find(
      (call) =>
        call.method === 'PUT' &&
        call.url ===
          '/api/organizations/org_1/reporting/projects/project_1/template',
    );
    expect(JSON.parse(String(overridePut?.body))).toEqual({
      templateKey: 'project.standard',
      templateVersion: 1,
    });
    expect(
      await screen.findByText('Project template set to project.standard v1.'),
    ).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Preview allowed data' }));
    expect(
      await screen.findByRole('table', { name: /Project metadata preview/ }),
    ).toBeInTheDocument();
    expect(
      screen.getByText('Preview rows were truncated at 25.'),
    ).toBeInTheDocument();
    expect(
      screen.getByText(/Truncation warning: this preview shows only the first 25 rows/),
    ).toBeInTheDocument();
    const secretHeader = screen.getByRole('columnheader', { name: /Secret/ });
    expect(secretHeader).toHaveTextContent('Secret (secret · Restricted · redacted)');
    expect(screen.getByText('Redacted')).toBeInTheDocument();
    const previewCall = calls.find(
      (call) => call.url === '/api/projects/project_1/reporting/preview',
    );
    const previewBody = JSON.parse(String(previewCall?.body));
    expect(previewBody).toMatchObject({
      reportKey: 'project.status',
      definitionVersion: 1,
      templateKey: 'project.standard',
      templateVersion: 1,
      timeZone: 'UTC',
      locale: 'en-US',
    });
    expect(previewBody).not.toHaveProperty('format');
    expect(calls.some((call) => call.url.endsWith('/reporting/generations') && call.method === 'POST')).toBe(false);

    await user.click(screen.getByRole('button', { name: 'Start generation' }));
    await waitFor(() =>
      expect(
        calls.some(
          (call) =>
            call.method === 'POST' &&
            call.url === '/api/projects/project_1/reporting/generations',
        ),
      ).toBe(true),
    );
    const generateCall = calls.find(
      (call) =>
        call.method === 'POST' &&
        call.url === '/api/projects/project_1/reporting/generations',
    );
    expect(new Headers(generateCall?.headers).get('Idempotency-Key')).toBeTruthy();
    expect(JSON.parse(String(generateCall?.body))).toMatchObject({
      reportKey: 'project.status',
      definitionVersion: 1,
      format: 'xlsx',
    });
    expect(
      await screen.findByText('Generation gen_new queued (XLSX).'),
    ).toBeInTheDocument();

    expect(
      await screen.findByText(/The report renderer failed\./),
    ).toBeInTheDocument();
    expect(screen.getByText('report.renderer.failed')).toBeInTheDocument();
    const failedRow = screen.getByText('gen_failed').closest('tr')!;
    expect(within(failedRow).queryByRole('link', { name: /Download/ })).toBeNull();

    const completedRow = screen.getByText('gen_completed').closest('tr')!;
    await user.click(within(completedRow).getByRole('button', { name: 'View details' }));
    const detail = await screen.findByRole('region', {
      name: /Generation details/,
    });
    const downloadLink = within(detail).getByRole('link', { name: 'Download XLSX' });
    expect(downloadLink).toHaveAttribute(
      'href',
      '/api/projects/project_1/reporting/generations/gen_completed/download',
    );
    expect(
      await within(detail).findByText(/binding project/),
    ).toBeInTheDocument();

    await user.selectOptions(screen.getByLabelText('Compare baseline'), 'gen_completed');
    await user.selectOptions(screen.getByLabelText('Compare target'), 'gen_failed');
    const comparison = screen.getByRole('table', { name: 'Report generation comparison' });
    expect(within(comparison).getByRole('rowheader', { name: 'State' }).closest('tr')).toHaveTextContent('Completed');
    expect(within(comparison).getByRole('rowheader', { name: 'State' }).closest('tr')).toHaveTextContent('Failed');
    expect(within(comparison).getByRole('rowheader', { name: 'State' }).closest('tr')).toHaveTextContent('changed');

    await user.click(within(detail).getByRole('button', { name: 'Refresh generation' }));
    expect(
      await screen.findByText('The generation changed before this request could be applied.'),
    ).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Try again' }));
    await waitFor(() =>
      expect(
        screen.queryByText('The generation changed before this request could be applied.'),
      ).toBeNull(),
    );

    const newRow = screen.getByText('gen_new').closest('tr')!;
    await user.click(within(newRow).getByRole('button', { name: 'Cancel generation' }));
    await waitFor(() =>
      expect(
        calls.some(
          (call) =>
            call.method === 'POST' &&
            call.url ===
              '/api/projects/project_1/reporting/generations/gen_new/cancel',
        ),
      ).toBe(true),
    );
    expect(
      await screen.findByText('Cancellation requested for gen_new.'),
    ).toBeInTheDocument();
  });
});
