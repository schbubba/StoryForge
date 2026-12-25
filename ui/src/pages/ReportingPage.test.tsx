import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import type { Me } from '../api/client';
import { reply } from '../test/reply';
import { OrganizationProvider } from '../lib/organizationContext';
import { SessionPermissionsProvider } from '../lib/sessionPermissions';
import { ReportingPage } from './ReportingPage';
import { DefinitionBindings } from '../components/reporting/DefinitionBindings';

const permissions = [
  'reporting.read',
  'reporting.manage',
  'reporting.generate',
  'operations.read',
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

const catalog = {
  catalog: {
    datasets: [
      {
        id: 'operations.summary',
        label: 'Operations summary',
        description: 'Operations counts and summaries.',
        defaultRowLimit: 100,
        maxRowLimit: 500,
        fields: [
          {
            name: 'group',
            label: 'Group',
            valueType: 'text',
            sensitivity: 'public',
            reportable: true,
          },
          {
            name: 'key',
            label: 'Key',
            valueType: 'text',
            sensitivity: 'internal',
            reportable: true,
          },
          {
            name: 'secret',
            label: 'Secret',
            valueType: 'text',
            sensitivity: 'restricted',
            reportable: true,
          },
          {
            name: 'hidden',
            label: 'Hidden',
            valueType: 'text',
            sensitivity: 'internal',
            reportable: false,
          },
        ],
      },
    ],
    supportedBlocks: [
      'heading',
      'paragraph',
      'key_value',
      'metrics',
      'table',
      'image',
      'page_break',
      'lineage',
      'chart',
    ],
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
  allowedBlocks: catalog.catalog.supportedBlocks,
};

const templateRecord = {
  template,
  createdAt: '2026-12-20T00:00:00Z',
  updatedAt: '2026-12-20T00:00:00Z',
  publishedAt: '2026-12-20T00:00:00Z',
  archivedAt: null,
};

const definition = {
  schemaVersion: 'storyforge.report-definition/v1',
  organizationId: 'org_1',
  reportKey: 'project.status',
  version: 2,
  status: 'draft',
  title: 'Project status',
  scope: { kind: 'project' },
  formats: ['xlsx'],
  parameters: [],
  bindings: [
    { id: 'summary', provider: 'operations.summary', parameters: {} },
  ],
  sections: [
    { kind: 'heading', text: 'Project status' },
    { kind: 'table', title: 'Summary', bindingId: 'summary', columns: ['group'] },
  ],
  template: { templateKey: 'project.standard', version: 1 },
  fieldPolicy: 'provider-default',
  sensitivity: 'internal',
  reviewPolicy: 'none',
};

const draftRecord = {
  definition,
  createdAt: '2026-12-21T00:00:00Z',
  updatedAt: '2026-12-21T00:00:00Z',
  publishedAt: null,
  archivedAt: null,
};

const brandingResponse = {
  branding: {
    schemaVersion: 'storyforge.report-branding/v1',
    organizationId: 'org_1',
    colors: { primary: '#1F2937', accent: '#2563EB', background: '#FFFFFF' },
    headerText: null,
    footerText: null,
    logo: null,
  },
  updatedAt: null,
};

function renderPage(session = identity) {
  return render(
    <MemoryRouter initialEntries={['/reporting']}>
      <SessionPermissionsProvider identity={session}>
        <OrganizationProvider identity={orgIdentity}>
          <ReportingPage />
        </OrganizationProvider>
      </SessionPermissionsProvider>
    </MemoryRouter>,
  );
}

afterEach(() => vi.unstubAllGlobals());

describe('DefinitionBindings', () => {
  it('clears fields from sections that reference a binding whose dataset changes', async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    const multiDatasetCatalog = {
      ...catalog,
      catalog: {
        ...catalog.catalog,
        datasets: [
          ...catalog.catalog.datasets,
          {
            id: 'project.metadata',
            label: 'Project metadata',
            description: 'Project metadata rows.',
            defaultRowLimit: 100,
            maxRowLimit: 500,
            fields: [
              {
                name: 'summary',
                label: 'Summary',
                valueType: 'text',
                sensitivity: 'internal',
                reportable: true,
              },
            ],
          },
        ],
      },
    };
    render(
      <DefinitionBindings
        draft={{ ...definition, sections: [
          ...definition.sections,
          { kind: 'metrics', title: 'Totals', bindingId: 'summary', metrics: ['count'] } as any,
        ] } as any}
        catalog={multiDatasetCatalog as any}
        disabled={false}
        onChange={onChange}
      />,
    );
    await user.selectOptions(screen.getByLabelText('Catalog dataset'), 'project.metadata');
    expect(onChange).toHaveBeenCalledTimes(1);
    const next = onChange.mock.calls[0][0];
    expect(next.bindings[0].provider).toBe('project.metadata');
    expect(next.sections[1]).toMatchObject({ bindingId: 'summary', columns: null, metrics: null });
    expect(next.sections[2]).toMatchObject({ bindingId: 'summary', columns: null, metrics: null });
    expect(next.sections[0]).toEqual(definition.sections[0]);
  });
});

describe('ReportingPage', () => {
  it('denies access and skips reporting requests without reporting.read', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      if (String(input) === '/api/auth/me') {
        return Promise.resolve(reply({ ...identity, permissions: ['project.read'] }));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    renderPage({ ...identity, permissions: ['project.read'] });
    expect(await screen.findByText('Permission required')).toBeInTheDocument();
    expect(
      screen.getByText('Viewing reports needs the reporting.read permission.'),
    ).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(([input]) => String(input).includes('/reporting/')),
    ).toBe(false);
  });

  it('edits catalog-driven definition drafts, publishes, archives and creates new versions', async () => {
    const user = userEvent.setup();
    let definitions: any[] = [draftRecord];
    const calls: Array<{ url: string; method: string; body?: string; headers?: HeadersInit }> = [];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      calls.push({
        url,
        method,
        body: typeof init?.body === 'string' ? init.body : undefined,
        headers: init?.headers,
      });
      if (url === '/api/organizations/org_1/reporting/catalog') {
        return Promise.resolve(reply(catalog));
      }
      if (url === '/api/organizations/org_1/reporting/definitions' && method === 'GET') {
        return Promise.resolve(reply(definitions));
      }
      if (url === '/api/organizations/org_1/reporting/templates' && method === 'GET') {
        return Promise.resolve(reply([templateRecord]));
      }
      if (url === '/api/organizations/org_1/reporting/branding' && method === 'GET') {
        return Promise.resolve(reply(brandingResponse));
      }
      if (url.startsWith('/api/organizations/org_1/reporting/generations')) {
        return Promise.resolve(reply([]));
      }
      if (
        url ===
          '/api/organizations/org_1/reporting/definitions/project.status/versions/2' &&
        method === 'PUT'
      ) {
        const body = JSON.parse(String(init?.body));
        const record = {
          ...draftRecord,
          definition: { ...body, status: 'draft', version: 2 },
          updatedAt: '2026-12-22T00:00:00Z',
        };
        definitions = [record];
        return Promise.resolve(reply(record));
      }
      if (
        url ===
          '/api/organizations/org_1/reporting/definitions/project.status/versions/2/publish' &&
        method === 'POST'
      ) {
        const record = {
          ...definitions[0],
          definition: { ...definitions[0].definition, status: 'published' },
          publishedAt: '2026-12-22T01:00:00Z',
        };
        definitions = [record];
        return Promise.resolve(reply(record));
      }
      if (
        url === '/api/organizations/org_1/reporting/definitions/project.status/versions' &&
        method === 'POST'
      ) {
        const body = JSON.parse(String(init?.body));
        const record = {
          definition: { ...body, status: 'draft', version: 3 },
          createdAt: '2026-12-22T02:00:00Z',
          updatedAt: '2026-12-22T02:00:00Z',
          publishedAt: null,
          archivedAt: null,
        };
        definitions = [record, ...definitions];
        return Promise.resolve(reply(record, 201));
      }
      if (
        url ===
          '/api/organizations/org_1/reporting/definitions/project.status/versions/3/archive' &&
        method === 'POST'
      ) {
        const record = {
          ...definitions[0],
          definition: { ...definitions[0].definition, status: 'archived' },
          archivedAt: '2026-12-22T03:00:00Z',
        };
        definitions = [record, ...definitions.slice(1)];
        return Promise.resolve(reply(record));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    renderPage();

    expect(
      await screen.findByRole('heading', { name: 'Edit project.status v2 (Draft)' }),
    ).toBeInTheDocument();
    const definitionsSection = screen
      .getByRole('heading', { name: 'Report definitions' })
      .closest('section')!;
    const restricted = screen.getByRole('checkbox', {
      name: /Secret \(secret\) — restricted fields are never allowed/,
    });
    expect(restricted).toBeDisabled();
    const hidden = screen.getByRole('checkbox', {
      name: /Hidden \(hidden\) — not reportable/,
    });
    expect(hidden).toBeDisabled();
    const keyField = screen.getByRole('checkbox', { name: /Key \(key\)/ });
    await user.click(keyField);
    const definitionEditor = screen
      .getByRole('heading', { name: 'Edit project.status v2 (Draft)' })
      .closest('section')!;
    const titleInput = within(definitionEditor).getByLabelText('Title', {
      selector: 'input',
    });
    await user.clear(titleInput);
    await user.type(titleInput, 'Project status updated');
    await user.click(within(definitionsSection).getByRole('button', { name: 'Save draft' }));
    await waitFor(() =>
      expect(calls.some((call) => call.method === 'PUT')).toBe(true),
    );
    const put = calls.find((call) => call.method === 'PUT');
    const putBody = JSON.parse(String(put?.body));
    expect(putBody.title).toBe('Project status updated');
    expect(putBody.sections[1].columns).toEqual(['group', 'key']);
    expect(await screen.findByText('Saved draft project.status v2.')).toBeInTheDocument();

    await user.click(within(definitionsSection).getByRole('button', { name: 'Publish version' }));
    const publishDialog = await screen.findByRole('dialog', {
      name: 'Publish definition version',
    });
    await user.click(within(publishDialog).getByRole('button', { name: 'Publish' }));
    await waitFor(() =>
      expect(calls.some((call) => call.url.endsWith('/versions/2/publish'))).toBe(true),
    );
    expect(
      await screen.findByText('Published project.status v2 (Published).'),
    ).toBeInTheDocument();

    await user.click(
      within(definitionsSection).getByRole('button', { name: 'New draft version from v2' }),
    );
    expect(
      await screen.findByRole('heading', { name: 'New draft from project.status v2' }),
    ).toBeInTheDocument();
    await user.click(
      within(definitionsSection).getByRole('button', { name: 'Save new draft version' }),
    );
    await waitFor(() =>
      expect(
        calls.some(
          (call) =>
            call.method === 'POST' &&
            call.url ===
              '/api/organizations/org_1/reporting/definitions/project.status/versions',
        ),
      ).toBe(true),
    );
    expect(
      await screen.findByText('Saved draft project.status v3.'),
    ).toBeInTheDocument();

    await user.click(within(definitionsSection).getByRole('button', { name: 'Archive version' }));
    const archiveDialog = await screen.findByRole('dialog', {
      name: 'Archive definition version',
    });
    await user.click(within(archiveDialog).getByRole('button', { name: 'Archive' }));
    await waitFor(() =>
      expect(calls.some((call) => call.url.endsWith('/versions/3/archive'))).toBe(true),
    );
    expect(
      await screen.findByText('Archived project.status v3 (Archived).'),
    ).toBeInTheDocument();
  });

  it('manages template versions and saves branding changes', async () => {
    const user = userEvent.setup();
    let templates: any[] = [templateRecord];
    const calls: Array<{ url: string; method: string; body?: string }> = [];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = init?.method ?? 'GET';
      calls.push({ url, method, body: typeof init?.body === 'string' ? init.body : undefined });
      if (url === '/api/organizations/org_1/reporting/catalog') {
        return Promise.resolve(reply(catalog));
      }
      if (url === '/api/organizations/org_1/reporting/definitions') {
        return Promise.resolve(reply([]));
      }
      if (url === '/api/organizations/org_1/reporting/templates' && method === 'GET') {
        return Promise.resolve(reply(templates));
      }
      if (url === '/api/organizations/org_1/reporting/branding' && method === 'GET') {
        return Promise.resolve(reply(brandingResponse));
      }
      if (url.startsWith('/api/organizations/org_1/reporting/generations')) {
        return Promise.resolve(reply([]));
      }
      if (
        url === '/api/organizations/org_1/reporting/templates/project.standard/versions' &&
        method === 'POST'
      ) {
        const body = JSON.parse(String(init?.body));
        const record = {
          template: { ...body, status: 'draft', version: 2 },
          createdAt: '2026-12-22T00:00:00Z',
          updatedAt: '2026-12-22T00:00:00Z',
          publishedAt: null,
          archivedAt: null,
        };
        templates = [record, ...templates];
        return Promise.resolve(reply(record, 201));
      }
      if (
        url ===
          '/api/organizations/org_1/reporting/templates/project.standard/versions/2/publish' &&
        method === 'POST'
      ) {
        const record = {
          ...templates[0],
          template: { ...templates[0].template, status: 'published' },
          publishedAt: '2026-12-22T01:00:00Z',
        };
        templates = [record, ...templates.slice(1)];
        return Promise.resolve(reply(record));
      }
      if (
        url === '/api/organizations/org_1/reporting/branding' &&
        method === 'PUT'
      ) {
        const body = JSON.parse(String(init?.body));
        return Promise.resolve(
          reply({ branding: body, updatedAt: '2026-12-22T02:00:00Z' }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    renderPage();

    expect(
      await screen.findByRole('heading', {
        name: 'Edit project.standard v1 (Published)',
      }),
    ).toBeInTheDocument();
    const templatesSection = screen
      .getByRole('heading', { name: 'Report templates' })
      .closest('section')!;
    await user.click(
      within(templatesSection).getByRole('button', { name: 'New draft version from v1' }),
    );
    const templateEditor = screen
      .getByRole('heading', { name: 'New draft from project.standard v1' })
      .closest('section')!;
    const titleInput = within(templateEditor).getByLabelText('Title', {
      selector: 'input',
    });
    await user.clear(titleInput);
    await user.type(titleInput, 'Standard project template v2');
    await user.click(within(templatesSection).getByRole('checkbox', { name: /Chart \(chart\)/ }));
    await user.click(
      within(templatesSection).getByRole('button', { name: 'Save new draft version' }),
    );
    await waitFor(() =>
      expect(
        calls.some(
          (call) =>
            call.method === 'POST' &&
            call.url ===
              '/api/organizations/org_1/reporting/templates/project.standard/versions',
        ),
      ).toBe(true),
    );
    const post = calls.find(
      (call) =>
        call.method === 'POST' &&
        call.url ===
          '/api/organizations/org_1/reporting/templates/project.standard/versions',
    );
    const posted = JSON.parse(String(post?.body));
    expect(posted.title).toBe('Standard project template v2');
    expect(posted.allowedBlocks).not.toContain('chart');
    expect(
      await screen.findByText('Saved draft project.standard v2.'),
    ).toBeInTheDocument();
    await user.click(within(templatesSection).getByRole('button', { name: 'Publish version' }));
    const dialog = await screen.findByRole('dialog', {
      name: 'Publish template version',
    });
    await user.click(within(dialog).getByRole('button', { name: 'Publish' }));
    expect(
      await screen.findByText('Published project.standard v2 (Published).'),
    ).toBeInTheDocument();

    const branding = screen
      .getByRole('heading', { name: 'Report branding' })
      .closest('section')!;
    const headerInput = within(branding).getByLabelText('Header text (optional)', {
      selector: 'input',
    });
    await user.type(headerInput, 'Studio report');
    await user.click(screen.getByRole('button', { name: 'Save branding' }));
    await waitFor(() =>
      expect(
        calls.some(
          (call) =>
            call.method === 'PUT' &&
            call.url === '/api/organizations/org_1/reporting/branding',
        ),
      ).toBe(true),
    );
    expect(
      await screen.findByText('Organization report branding saved.'),
    ).toBeInTheDocument();
  });
});
