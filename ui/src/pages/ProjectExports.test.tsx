import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { SessionPermissionsProvider } from '../lib/sessionPermissions';
import { ProjectExportPanel } from '../components/ProjectExportPanel';
import { ProjectPage } from './ProjectPage';

const detail = {
  projectId: 'project_1',
  name: 'First project',
  description: 'One body of work.',
  status: 'active' as const,
  createdAt: '2026-12-13T00:00:00Z',
  updatedAt: '2026-12-13T00:00:00Z',
};

const run = {
  runId: 'run_inside',
  workflowId: 'kit',
  workflowVersion: '1.0.0',
  status: 'succeeded',
  error: null,
  createdAt: '2026-12-13T00:00:00Z',
  updatedAt: '2026-12-13T00:00:00Z',
  projectId: 'project_1',
};

const workflow = {
  id: 'kit',
  name: 'Kit workflow',
  version: '1.0.0',
  description: 'Makes a kit.',
  schema: 'storyforge.workflow/v2',
  path: 'workflows/kit',
  metadata: {},
  runtimeContract: 'storyforge.workflow-runtime/v1',
  requiredCapabilities: [],
  inputs: [],
  outputs: [
    { name: 'kit', model: 'models/kit.yaml', from: 'bundle.bundle' },
    {
      name: 'manifest',
      model: 'models/manifest.yaml',
      from: 'bundle.manifest',
    },
    { name: 'missing', model: 'models/later.yaml', from: 'later.asset' },
  ],
  models: [],
  steps: [],
};

const bundleVersion = {
  artifactId: 'kit:bundle',
  version: 2,
  artifactType: 'step-output',
  status: 'draft',
  contentHash: 'b'.repeat(64),
  runId: 'run_inside',
  stepId: 'bundle',
  attempt: 1,
  mediaType: 'application/zip',
  byteLength: 321,
  createdAt: '2026-12-13T00:00:00Z',
};

const families = [
  {
    artifactId: 'kit:bundle',
    artifactType: 'step-output',
    versions: [
      { ...bundleVersion, version: 1, contentHash: 'a'.repeat(64) },
      bundleVersion,
    ],
  },
];

function page(items: unknown[], hasMore = false) {
  return {
    families: items,
    offset: 0,
    limit: 200,
    total: items.length,
    hasMore,
  };
}

const qaReady = {
  projectId: 'project_1',
  gate: { ready: true, blockers: [] },
  summary: {
    artifactFamilies: 1,
    approved: 1,
    rejected: 0,
    pending: 0,
    blockers: [],
  },
  reports: [],
};

function stubFetch(extra: Record<string, unknown> = {}) {
  const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    const method = init?.method ?? 'GET';
    const key = `${method} ${url}`;
    const asReply = (value: unknown) => {
      const candidate =
        typeof value === 'function'
          ? (value as (request: RequestInit | undefined) => unknown)(init)
          : value;
      if (
        candidate &&
        typeof candidate === 'object' &&
        'then' in candidate
      ) {
        return candidate as Promise<Response>;
      }
      return candidate &&
        typeof candidate === 'object' &&
        'ok' in candidate &&
        'headers' in candidate
        ? (candidate as Response)
        : reply(candidate);
    };
    if (url in extra) {
      return Promise.resolve(asReply(extra[url]));
    }
    if (method !== 'GET' && key in extra) {
      return Promise.resolve(asReply(extra[key]));
    }
    if (url === '/api/auth/me') {
      return Promise.resolve(
        reply({
          mode: 'Network',
          actor: 'owner',
          scopes: ['read', 'run', 'approve', 'admin'],
          kind: 'owner',
        }),
      );
    }
    if (url === '/api/projects/project_1') {
      return Promise.resolve(reply(detail));
    }
    if (url === '/api/projects/project_1/approvals') {
      return Promise.resolve(reply([]));
    }
    if (url === '/api/projects/project_1/connections') {
      return Promise.resolve(reply({ grants: [] }));
    }
    if (url === '/api/connections') {
      return Promise.resolve(reply({ connections: [] }));
    }
    if (url === '/api/projects/project_1/runs?limit=200&offset=0') {
      return Promise.resolve(reply([run]));
    }
    if (url === '/api/projects/project_1/artifacts?limit=200&offset=0') {
      return Promise.resolve(reply(page(families)));
    }
    if (url === '/api/workflows/kit/1.0.0') {
      return Promise.resolve(reply(workflow));
    }
    if (url === '/api/projects/project_1/qa/status') {
      return Promise.resolve(reply(qaReady));
    }
    if (url === '/api/projects/project_1/reporting/catalog') {
      return Promise.resolve(
        reply({
          catalog: {
            datasets: [],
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
          },
          formats: ['xlsx', 'docx'],
        }),
      );
    }
    if (url === '/api/projects/project_1/reporting/definitions') {
      return Promise.resolve(reply([]));
    }
    if (url === '/api/projects/project_1/reporting/generations?limit=50') {
      return Promise.resolve(reply([]));
    }
    if (url.includes('/ratings?projectId=')) {
      return Promise.resolve(reply({ ratings: [], count: 0, average: null }));
    }
    if (/^\/api\/projects\/[^/]+\/revisions$/.test(url)) {
      return Promise.resolve(reply({ revisions: [], count: 0 }));
    }
    return Promise.resolve(reply({ error: 'not found' }, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

function renderPage() {
  return render(
    <MemoryRouter initialEntries={['/projects/project_1']}>
      <Routes>
        <Route path="/projects/:projectId" element={<ProjectPage />} />
      </Routes>
    </MemoryRouter>,
  );
}

afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

describe('Project deliverables and exports', () => {
  it('shows declared deliverables with produced artifact versions, run lineage and missing outputs', async () => {
    stubFetch();

    renderPage();

    expect(
      await screen.findByRole('heading', {
        name: 'Kit workflow kit@1.0.0',
      }),
    ).toBeInTheDocument();
    expect(
      screen.getByText(/models\/kit\.yaml · from bundle\.bundle/),
    ).toBeInTheDocument();
    const artifactLinks = screen.getAllByRole('link', {
      name: 'Open kit:bundle@2',
    });
    expect(artifactLinks.length).toBeGreaterThan(0);
    expect(artifactLinks[0]).toHaveAttribute(
      'href',
      '/artifacts?project=project_1&artifact=kit%3Abundle&version=2',
    );
    expect(
      screen.getAllByRole('link', { name: 'Run run_inside' }).length,
    ).toBeGreaterThan(0);
    expect(screen.getByText('Not produced yet.')).toBeInTheDocument();
    expect(document.body.textContent).not.toContain('C:\\');
  });

  it('shows an open review gate instead of offering export and links each blocker', async () => {
    const blocker = {
      code: 'artifact-not-approved',
      artifactId: 'outline',
      version: 2,
      message: "Artifact 'outline@2' has no decision.",
    };
    const fetchMock = stubFetch({
      '/api/projects/project_1/qa/status': {
        projectId: 'project_1',
        gate: { ready: false, blockers: [blocker] },
        summary: {
          artifactFamilies: 1,
          approved: 0,
          rejected: 0,
          pending: 1,
          blockers: [blocker],
        },
        reports: [],
      },
    });

    renderPage();

    expect(
      await screen.findByRole('heading', {
        name: 'Export blocked by the review gate',
      }),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Export project' }),
    ).not.toBeInTheDocument();
    const links = screen.getAllByRole('link', { name: 'Open outline@2' });
    expect(links.length).toBeGreaterThan(0);
    for (const link of links) {
      expect(link).toHaveAttribute(
        'href',
        '/artifacts?project=project_1&artifact=outline&version=2',
      );
    }
    expect(
      fetchMock.mock.calls.some(
        ([url, init]) =>
          String(url) === '/api/projects/project_1/exports' &&
          init?.method === 'POST',
      ),
    ).toBe(false);
  });

  it('shows that export needs an approved artifact when the gate has no approved result', async () => {
    stubFetch({
      '/api/projects/project_1/qa/status': {
        projectId: 'project_1',
        gate: { ready: true, blockers: [] },
        summary: {
          artifactFamilies: 1,
          approved: 0,
          rejected: 0,
          pending: 0,
          blockers: [],
        },
        reports: [],
      },
    });

    renderPage();

    expect(
      await screen.findByText(/Export needs at least one approved artifact version/),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Export project' }),
    ).not.toBeInTheDocument();
  });

  it('keeps a completed export, safe lineage links and download state after a reload', async () => {
    const fetchMock = stubFetch({
      'POST /api/projects/project_1/exports': {
        exportId: 'export-20261214T000000Z-abcd1234',
        projectId: 'project_1',
        fileName: '../../owner/secret-project.md',
        mediaType: 'text/markdown; charset=utf-8',
        sizeBytes: 124,
        createdAt: '2026-12-14T00:00:00Z',
        downloadUrl: 'C:\\owner\\absolute-export.md',
      },
    });

    const first = renderPage();
    fireEvent.click(
      await screen.findByRole('button', { name: 'Export project' }),
    );

    expect(await screen.findByText('Export completed')).toBeInTheDocument();
    expect(screen.getByText('secret-project.md')).toBeInTheDocument();
    expect(
      screen.getByText('Export completed').closest('.export-complete'),
    ).toHaveTextContent(/Markdown document \(\.md\)/);
    const downloads = screen.getAllByRole('link', { name: 'Download export' });
    expect(downloads).toHaveLength(1);
    expect(downloads[0]).toHaveAttribute(
      'href',
      '/api/exports/export-20261214T000000Z-abcd1234',
    );
    expect(downloads[0]).toHaveAttribute('download', 'secret-project.md');
    expect(
      document.body.textContent,
    ).not.toContain('absolute-export.md');
    expect(document.body.textContent).not.toContain('owner');
    expect(document.body.textContent).not.toContain('C:\\');

    const stored = sessionStorage.getItem('storivara.lastExport.v1.project_1');
    expect(stored).not.toBeNull();
    expect(stored).not.toContain('downloadUrl');
    expect(stored).not.toContain('absolute-export');
    expect(stored).not.toContain('../../owner');
    expect(stored).toContain('secret-project.md');

    first.unmount();
    renderPage();

    expect(await screen.findByText('Export completed')).toBeInTheDocument();
    expect(
      (await screen.findAllByRole('link', { name: 'Open kit:bundle@2' })).length,
    ).toBeGreaterThan(0);
    expect(
      screen.getByRole('link', { name: 'Download export' }),
    ).toHaveAttribute(
      'href',
      '/api/exports/export-20261214T000000Z-abcd1234',
    );
    expect(
      screen
        .getAllByRole('link', { name: 'Run run_inside' })
        .some((link) => link.getAttribute('href') === '/runs/run_inside'),
    ).toBe(true);
    expect(
      fetchMock.mock.calls.filter(
        ([url, init]) =>
          String(url) === '/api/projects/project_1/exports' &&
          init?.method === 'POST',
      ),
    ).toHaveLength(1);
  });

  it('shows export progress while the export request is running', async () => {
    let resolveExport: ((value: Response) => void) | undefined;
    stubFetch({
      'POST /api/projects/project_1/exports': () =>
        new Promise<Response>((resolve) => {
          resolveExport = resolve;
        }),
    });

    renderPage();
    fireEvent.click(
      await screen.findByRole('button', { name: 'Export project' }),
    );

    expect(
      await screen.findByRole('button', { name: 'Exporting…' }),
    ).toBeDisabled();
    expect(
      screen.getByText('Exporting approved artifacts into one file…'),
    ).toBeInTheDocument();
    expect(screen.queryByText('Export completed')).not.toBeInTheDocument();

    resolveExport?.(
      reply({
        exportId: 'export-progress',
        projectId: 'project_1',
        fileName: 'first-project.md',
        mediaType: 'text/markdown; charset=utf-8',
        sizeBytes: 20,
        createdAt: '2026-12-14T00:00:00Z',
        downloadUrl: '/api/exports/export-progress',
      }),
    );

    expect(await screen.findByText('Export completed')).toBeInTheDocument();
    expect(
      screen.getByRole('link', { name: 'Download export' }),
    ).toHaveAttribute('href', '/api/exports/export-progress');
  });

  it('shows an export failure explicitly and offers retry without a download action', async () => {
    let attempts = 0;
    const fetchMock = stubFetch({
      'POST /api/projects/project_1/exports': () => {
        attempts += 1;
        if (attempts === 1) {
          return reply({ error: 'Export failed.' }, 500, {
            'X-Request-Id': 'req_export_failed',
          });
        }
        return reply({
          exportId: 'export-retry',
          projectId: 'project_1',
          fileName: 'first-project.md',
          mediaType: 'text/markdown; charset=utf-8',
          sizeBytes: 10,
          createdAt: '2026-12-14T00:00:00Z',
          downloadUrl: '/api/exports/export-retry',
        });
      },
    });

    renderPage();
    fireEvent.click(
      await screen.findByRole('button', { name: 'Export project' }),
    );

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Export failed');
    expect(alert).toHaveTextContent('Export failed.');
    expect(alert).toHaveTextContent('req_export_failed');
    expect(
      screen.queryByRole('link', { name: 'Download export' }),
    ).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('Export completed')).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(
        ([url, init]) =>
          String(url) === '/api/projects/project_1/exports' &&
          init?.method === 'POST',
      ),
    ).toHaveLength(2);
  });

  it('ignores malformed stored export state and does not show paths', async () => {
    sessionStorage.setItem(
      'storivara.lastExport.v1.project_1',
      JSON.stringify({
        export: {
          exportId: '../escape',
          projectId: 'project_1',
          fileName: 'C:\\owner\\secret.md',
          mediaType: 'text/markdown',
          sizeBytes: 1,
          createdAt: '2026-12-14T00:00:00Z',
        },
        sources: [],
      }),
    );
    stubFetch();

    renderPage();

    expect(
      await screen.findByRole('heading', { name: 'Export' }),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(
        screen.getByRole('button', { name: 'Export project' }),
      ).toBeInTheDocument(),
    );
    expect(screen.queryByText('Export completed')).not.toBeInTheDocument();
    expect(document.body.textContent).not.toContain('C:\\');
    expect(document.body.textContent).not.toContain('escape');
  });

  it('uses the latest accepted revision version for deliverables and export lineage', async () => {
    const revisionVersion = {
      ...bundleVersion,
      version: 3,
      artifactType: 'revision',
      status: 'draft',
      stepId: 'revision',
      runId: 'revision_run_1',
      contentHash: 'c'.repeat(64),
    };
    stubFetch({
      '/api/projects/project_1/artifacts?limit=200&offset=0': page([
        {
          ...families[0],
          versions: [...families[0].versions, revisionVersion],
        },
      ]),
      'POST /api/projects/project_1/exports': {
        exportId: 'export-revision',
        projectId: 'project_1',
        fileName: 'first-project.md',
        mediaType: 'text/markdown; charset=utf-8',
        sizeBytes: 20,
        createdAt: '2026-12-14T00:00:00Z',
        downloadUrl: '/api/exports/export-revision',
      },
    });

    renderPage();

    expect(
      (await screen.findAllByRole('link', { name: 'Open kit:bundle@3' })).length,
    ).toBeGreaterThan(0);
    expect(
      screen.queryByRole('link', { name: 'Run revision_run_1' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('link', { name: 'Open kit:bundle@2' }),
    ).not.toBeInTheDocument();

    fireEvent.click(
      await screen.findByRole('button', { name: 'Export project' }),
    );
    expect(await screen.findByText('Export completed')).toBeInTheDocument();
    const lineage = screen.getByText('Export completed').closest('.export-complete');
    expect(lineage).toHaveTextContent('kit:bundle@3');
    expect(lineage).not.toHaveTextContent('revision_run_1');
    expect(lineage).not.toHaveTextContent('kit:bundle@2');
  });

  it('loads later artifact pages for deliverables and export lineage', async () => {
    const otherFamily = {
      artifactId: 'kit:other',
      artifactType: 'step-output',
      versions: [
        {
          ...bundleVersion,
          artifactId: 'kit:other',
          version: 1,
          stepId: 'other',
        },
      ],
    };
    stubFetch({
      '/api/projects/project_1/artifacts?limit=200&offset=0': {
        families: [otherFamily],
        offset: 0,
        limit: 200,
        total: 2,
        hasMore: true,
      },
      '/api/projects/project_1/artifacts?limit=200&offset=1': {
        families,
        offset: 1,
        limit: 200,
        total: 2,
        hasMore: false,
      },
      'POST /api/projects/project_1/exports': {
        exportId: 'export-paged',
        projectId: 'project_1',
        fileName: 'first-project.md',
        mediaType: 'text/markdown; charset=utf-8',
        sizeBytes: 20,
        createdAt: '2026-12-14T00:00:00Z',
        downloadUrl: '/api/exports/export-paged',
      },
    });

    renderPage();

    expect(
      (await screen.findAllByRole('link', { name: 'Open kit:bundle@2' })).length,
    ).toBeGreaterThan(0);
    fireEvent.click(
      await screen.findByRole('button', { name: 'Export project' }),
    );
    expect(await screen.findByText('Export completed')).toBeInTheDocument();
    const lineage = screen.getByText('Export completed').closest('.export-complete');
    expect(lineage).toHaveTextContent('kit:bundle@2');
    expect(lineage).toHaveTextContent('kit:other@1');
  });

  it('labels a 409 refusal with no blockers as blocked and offers no retry', async () => {
    stubFetch({
      'POST /api/projects/project_1/exports': reply(
        {
          error: 'The project has no approved artifact to export.',
          blockers: [],
        },
        409,
        { 'X-Request-Id': 'req_export_blocked' },
      ),
    });

    renderPage();
    fireEvent.click(
      await screen.findByRole('button', { name: 'Export project' }),
    );

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Export blocked');
    expect(alert).not.toHaveTextContent('Export failed');
    expect(alert).toHaveTextContent(
      'The project has no approved artifact to export.',
    );
    expect(alert).toHaveTextContent('req_export_blocked');
    expect(
      screen.queryByRole('button', { name: 'Try again' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Export project' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('link', { name: 'Download export' }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByRole('link', { name: 'Review artifact versions' }),
    ).toHaveAttribute('href', '/artifacts?project=project_1');
  });

  it('hides export after a failed gate refresh and retries the gate', async () => {
    let gateCalls = 0;
    stubFetch({
      '/api/projects/project_1/qa/status': () => {
        gateCalls += 1;
        if (gateCalls === 2) {
          return reply({ error: 'Gate refresh failed.' }, 500, {
            'X-Request-Id': 'req_gate_refresh',
          });
        }
        return qaReady;
      },
    });

    const { rerender } = render(
      <MemoryRouter>
        <SessionPermissionsProvider identity={{ scopes: ['read', 'run'] }}>
          <ProjectExportPanel
            projectId="project_1"
            project={detail}
            refreshToken={0}
          />
        </SessionPermissionsProvider>
      </MemoryRouter>,
    );
    expect(
      await screen.findByRole('button', { name: 'Export project' }),
    ).toBeEnabled();

    rerender(
      <MemoryRouter>
        <SessionPermissionsProvider identity={{ scopes: ['read', 'run'] }}>
          <ProjectExportPanel
            projectId="project_1"
            project={detail}
            refreshToken={1}
          />
        </SessionPermissionsProvider>
      </MemoryRouter>,
    );

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Gate refresh failed.');
    expect(alert).toHaveTextContent('req_gate_refresh');
    await waitFor(() =>
      expect(
        screen.queryByRole('button', { name: 'Export project' }),
      ).not.toBeInTheDocument(),
    );

    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(
      await screen.findByRole('button', { name: 'Export project' }),
    ).toBeEnabled();
  });

  it('loads later run pages for deliverable workflow discovery', async () => {
    const bulkRuns = Array.from({ length: 200 }, (_, index) => ({
      ...run,
      runId: `run_bulk_${index}`,
      workflowId: 'bulk-workflow',
    }));
    stubFetch({
      '/api/projects/project_1/runs?limit=200&offset=0': bulkRuns,
      '/api/projects/project_1/runs?limit=200&offset=200': [run],
      '/api/workflows/bulk-workflow/1.0.0': {
        ...workflow,
        id: 'bulk-workflow',
        outputs: [],
      },
    });

    renderPage();

    expect(
      await screen.findByRole('heading', {
        name: 'Kit workflow kit@1.0.0',
      }),
    ).toBeInTheDocument();
    expect(
      screen.getAllByRole('link', { name: 'Open kit:bundle@2' }).length,
    ).toBeGreaterThan(0);
  });

  it('includes uploaded source files in export lineage without a run link', async () => {
    const uploadFamily = {
      artifactId: 'upload_ref',
      artifactType: 'upload',
      versions: [
        {
          ...bundleVersion,
          artifactId: 'upload_ref',
          version: 1,
          artifactType: 'upload',
          status: 'draft',
          runId: '',
          stepId: '',
          contentHash: 'd'.repeat(64),
          mediaType: 'text/plain',
          byteLength: 5,
          fileName: 'brief.txt',
        },
      ],
    };
    stubFetch({
      '/api/projects/project_1/artifacts?limit=200&offset=0': page([
        ...families,
        uploadFamily,
      ]),
      'POST /api/projects/project_1/exports': {
        exportId: 'export-upload',
        projectId: 'project_1',
        fileName: 'first-project.md',
        mediaType: 'text/markdown; charset=utf-8',
        sizeBytes: 20,
        createdAt: '2026-12-14T00:00:00Z',
        downloadUrl: '/api/exports/export-upload',
      },
    });

    renderPage();
    fireEvent.click(
      await screen.findByRole('button', { name: 'Export project' }),
    );

    expect(await screen.findByText('Export completed')).toBeInTheDocument();
    const lineage = screen
      .getByText('Export completed')
      .closest('.export-complete');
    expect(lineage).not.toBeNull();
    const uploadLink = screen.getByRole('link', { name: 'upload_ref@1' });
    expect(uploadLink).toHaveAttribute(
      'href',
      '/artifacts?project=project_1&artifact=upload_ref&version=1',
    );
  });
});
