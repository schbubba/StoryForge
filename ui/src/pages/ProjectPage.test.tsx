import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes, useNavigate } from 'react-router-dom';
import { reply } from '../test/reply';
import { ProjectPage } from './ProjectPage';

const detail = {
  projectId: 'project_1',
  name: 'First project',
  description: 'One body of work.',
  status: 'active',
  createdAt: '2026-12-13T00:00:00Z',
  updatedAt: '2026-12-13T00:00:00Z',
};

const run = {
  runId: 'run_inside',
  workflowId: 'short-drama-episode',
  workflowVersion: '1.0.0',
  status: 'succeeded',
  error: null,
  createdAt: '2026-12-13T00:00:00Z',
  updatedAt: '2026-12-13T00:00:00Z',
  projectId: 'project_1',
};

const versionOne = {
  artifactId: 'outline',
  version: 1,
  artifactType: 'step-output',
  status: 'draft',
  contentHash: 'a'.repeat(64),
  runId: 'run_inside',
  stepId: 'outline',
  attempt: 1,
  mediaType: 'application/json',
  byteLength: 24,
  createdAt: '2026-12-13T00:00:00Z',
};

const versionTwo = { ...versionOne, version: 2, contentHash: 'b'.repeat(64) };

const contentLink =
  '/api/artifacts/outline/versions/2/content?projectId=project_1';

const versionDetail = {
  ...versionTwo,
  parents: [{ artifactId: 'outline', version: 1, role: 'primary' }],
  children: [],
  contentLink,
  diffLink: '/api/artifacts/outline/versions/2/diff?projectId=project_1',
};

const artifactsUrl = '/api/projects/project_1/artifacts?limit=200&offset=0';

function page(families: unknown[], hasMore = false, total?: number) {
  const items = families as { versions: unknown[] }[];
  return {
    families,
    offset: 0,
    limit: 200,
    total: total ?? items.reduce((sum, family) => sum + family.versions.length, 0),
    hasMore,
  };
}

function renderPage() {
  render(
    <MemoryRouter initialEntries={['/projects/project_1']}>
      <Routes>
        <Route path="/projects/:projectId" element={<ProjectPage />} />
      </Routes>
    </MemoryRouter>,
  );
}

function ProjectSwitcher() {
  const navigate = useNavigate();
  return (
    <>
      <button type="button" onClick={() => navigate('/projects/project_2')}>
        Next project
      </button>
      <ProjectPage />
    </>
  );
}

function stubFetch(extra: Record<string, unknown> = {}) {
  const fetchMock = vi.fn((input: RequestInfo | URL) => {
    const url = String(input);
    if (url in extra) {
      const value = extra[url];
      const resolved =
        typeof value === 'function'
          ? (value as () => unknown)()
          : value;
      return Promise.resolve(
        resolved instanceof Response ? resolved : reply(resolved),
      );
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
    if (/^\/api\/projects\/project_[12]\/connections$/.test(url)) {
      return Promise.resolve(reply({ grants: [] }));
    }
    if (/^\/api\/projects\/project_[12]\/reporting\/catalog$/.test(url)) {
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
    if (/^\/api\/projects\/project_[12]\/reporting\/definitions$/.test(url)) {
      return Promise.resolve(reply([]));
    }
    if (
      /^\/api\/projects\/project_[12]\/reporting\/generations\?limit=50$/.test(
        url,
      )
    ) {
      return Promise.resolve(reply([]));
    }
    if (url === '/api/connections') {
      return Promise.resolve(reply({ connections: [] }));
    }
    if (url === '/api/projects/project_1/runs?limit=200&offset=0') {
      return Promise.resolve(reply([run]));
    }
    if (url === artifactsUrl) {
      return Promise.resolve(reply(page([])));
    }
    if (/^\/api\/projects\/project_[12]\/qa\/status$/.test(url)) {
      const projectId = url.includes('project_2') ? 'project_2' : 'project_1';
      return Promise.resolve(
        reply({
          projectId,
          gate: { ready: true, blockers: [] },
          summary: {
            artifactFamilies: 1,
            approved: 1,
            rejected: 0,
            pending: 0,
            blockers: [],
          },
          reports: [],
        }),
      );
    }
    if (url === '/api/workflows/short-drama-episode/1.0.0') {
      return Promise.resolve(
        reply({
          id: 'short-drama-episode',
          name: 'Short-drama episode',
          version: '1.0.0',
          outputs: [],
        }),
      );
    }
    if (url.includes('/ratings?projectId=')) {
      return Promise.resolve(
        reply({ ratings: [], count: 0, average: null }),
      );
    }
    if (/^\/api\/projects\/[^/]+\/revisions$/.test(url)) {
      return Promise.resolve(reply({ revisions: [], count: 0 }));
    }
    return Promise.resolve(reply({ error: 'not found' }, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

afterEach(() => {
  vi.unstubAllGlobals();
  sessionStorage.clear();
});

describe('ProjectPage', () => {
  it('uses the project run route', async () => {
    const fetchMock = stubFetch();

    renderPage();

    expect(await screen.findByText('First project')).toBeInTheDocument();
    expect(await screen.findByText('run_inside')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/projects/project_1/runs?limit=200&offset=0',
      expect.anything(),
    );
  });

  it('exports the project, shows completion, lineage and one download action', async () => {
    const fetchMock = stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionOne],
        },
      ]),
      '/api/projects/project_1/exports': {
        exportId: 'export-1',
        projectId: 'project_1',
        fileName: 'first-project.md',
        mediaType: 'text/markdown; charset=utf-8',
        sizeBytes: 124,
        createdAt: '2026-12-14T00:00:00Z',
        downloadUrl: '/api/exports/export-1',
      },
    });

    renderPage();
    const format = await screen.findByLabelText('Format');
    expect(format).toHaveValue('markdown');
    expect(format).toHaveDisplayValue('Markdown document (.md)');
    fireEvent.click(screen.getByRole('button', { name: 'Export project' }));

    expect(await screen.findByText('Export completed')).toBeInTheDocument();
    const completion = screen.getByText('Export completed').closest('.export-complete');
    expect(completion).toHaveTextContent(/first-project\.md/);
    expect(completion).toHaveTextContent(/Markdown document \(\.md\)/);
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/projects/project_1/exports',
      expect.objectContaining({ method: 'POST' }),
    );
    const downloads = screen.getAllByRole('link', { name: 'Download export' });
    expect(downloads).toHaveLength(1);
    expect(downloads[0]).toHaveAttribute('href', '/api/exports/export-1');
    expect(downloads[0]).toHaveAttribute('download', 'first-project.md');
    expect(
      screen.getByRole('link', { name: 'outline@1' }),
    ).toHaveAttribute(
      'href',
      '/artifacts?project=project_1&artifact=outline&version=1',
    );
    expect(screen.getByRole('link', { name: 'Run run_inside' })).toHaveAttribute(
      'href',
      '/runs/run_inside',
    );
  });

  it('shows the review queue oldest first with run links', async () => {
    stubFetch({
      '/api/projects/project_1/approvals': [
        {
          runId: 'run_early',
          stepId: 'review',
          attempt: 1,
          ageSeconds: 7200,
          runLink: '/runs/run_early#step-review',
        },
        {
          runId: 'run_late',
          stepId: 'draft',
          attempt: 2,
          ageSeconds: 300,
          runLink: '/runs/run_late#step-draft',
        },
      ],
    });

    renderPage();

    expect(await screen.findByText(/2 pending approvals, oldest first/)).toBeInTheDocument();
    const items = screen.getAllByRole('listitem').filter((item) =>
      item.textContent?.includes('waiting'),
    );
    expect(items).toHaveLength(2);
    expect(items[0]).toHaveTextContent('run_early');
    expect(items[0]).toHaveTextContent('review');
    expect(items[0]).toHaveTextContent('attempt 1');
    expect(items[0]).toHaveTextContent('waiting 2 h');
    expect(items[1]).toHaveTextContent('run_late');
    expect(items[1]).toHaveTextContent('draft');
    expect(items[1]).toHaveTextContent('attempt 2');
    expect(screen.getByRole('link', { name: 'run_early' })).toHaveAttribute(
      'href',
      '/runs/run_early#step-review',
    );
  });

  it('shows the project review preference when one is set', async () => {
    stubFetch({
      '/api/projects/project_1': {
        ...detail,
        settings: { requireApproval: true, reviewer: 'sam' },
      },
    });

    renderPage();

    expect(
      await screen.findByText(/approval required · reviewer sam/),
    ).toBeInTheDocument();
  });

  it('shows the empty review state', async () => {
    stubFetch();

    renderPage();

    expect(await screen.findByText('No approvals are waiting.')).toBeInTheDocument();
  });

  it('names the runs that block an archive', async () => {
    stubFetch({
      '/api/projects/project_1/archive': new Response(
        JSON.stringify({
          error: 'Project has active runs, so it cannot be archived.',
          blockingRunIds: ['run_a', 'run_b'],
        }),
        { status: 409, headers: { 'Content-Type': 'application/json' } },
      ),
    });

    renderPage();

    fireEvent.click(await screen.findByText('Archive project'));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'cannot be archived',
    );
    expect(screen.getByRole('link', { name: 'run_a' })).toHaveAttribute(
      'href',
      '/runs/run_a',
    );
    expect(screen.getByRole('link', { name: 'run_b' })).toHaveAttribute(
      'href',
      '/runs/run_b',
    );
    fireEvent.click(screen.getByRole('button', { name: 'Reload project' }));
    await waitFor(() =>
      expect(screen.queryByRole('alert')).not.toBeInTheDocument(),
    );
  });

  it('hides archive from a session without admin scope', async () => {
    const fetchMock = stubFetch({
      '/api/auth/me': {
        mode: 'Network',
        actor: 'tablet',
        scopes: ['read', 'run'],
        kind: 'device',
      },
    });

    renderPage();

    expect(await screen.findByText('First project')).toBeInTheDocument();
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith('/api/auth/me', expect.anything()),
    );
    expect(
      screen.queryByRole('button', { name: 'Archive project' }),
    ).not.toBeInTheDocument();
  });

  it('hides restore from a session without admin scope', async () => {
    const fetchMock = stubFetch({
      '/api/auth/me': {
        mode: 'Network',
        actor: 'tablet',
        scopes: ['read', 'run'],
        kind: 'device',
      },
      '/api/projects/project_1': { ...detail, status: 'archived' },
    });

    renderPage();

    expect(await screen.findByText('First project')).toBeInTheDocument();
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith('/api/auth/me', expect.anything()),
    );
    expect(
      screen.queryByRole('button', { name: 'Restore project' }),
    ).not.toBeInTheDocument();
  });

  it('lets an admin archive an active project', async () => {
    const fetchMock = stubFetch({
      '/api/projects/project_1/archive': { ...detail, status: 'archived' },
    });

    renderPage();

    fireEvent.click(await screen.findByRole('button', { name: 'Archive project' }));

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/projects/project_1/archive',
        expect.objectContaining({ method: 'POST' }),
      ),
    );
    expect(
      await screen.findByRole('button', { name: 'Restore project' }),
    ).toBeInTheDocument();
  });

  it('lets an admin restore an archived project', async () => {
    const fetchMock = stubFetch({
      '/api/projects/project_1': { ...detail, status: 'archived' },
      '/api/projects/project_1/restore': { ...detail, status: 'active' },
    });

    renderPage();

    fireEvent.click(await screen.findByRole('button', { name: 'Restore project' }));

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/projects/project_1/restore',
        expect.objectContaining({ method: 'POST' }),
      ),
    );
    expect(
      await screen.findByRole('button', { name: 'Archive project' }),
    ).toBeInTheDocument();
  });

  it('shows an empty artifact state', async () => {
    stubFetch();

    renderPage();

    expect(await screen.findByText(/No artifacts yet/)).toBeInTheDocument();
  });

  it('groups artifact families by version', async () => {
    stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionOne, versionTwo],
        },
        {
          artifactId: 'draft',
          artifactType: 'step-output',
          versions: [{ ...versionOne, artifactId: 'draft' }],
        },
      ]),
    });

    renderPage();

    expect(await screen.findByRole('heading', { name: /outline/ })).toBeInTheDocument();
    expect(await screen.findByRole('heading', { name: /draft/ })).toBeInTheDocument();
    expect(screen.getAllByText('Version 1')).toHaveLength(2);
    expect(screen.getByText('Version 2')).toBeInTheDocument();
    expect(screen.getByText(/Showing 3 of 3 artifact versions/)).toBeInTheDocument();
  });

  it('loads older artifact pages', async () => {
    stubFetch({
      [artifactsUrl]: page(
        [
          {
            artifactId: 'outline',
            artifactType: 'step-output',
            versions: [versionOne],
          },
        ],
        true,
        2,
      ),
      '/api/projects/project_1/artifacts?limit=200&offset=1': page(
        [
          {
            artifactId: 'outline',
            artifactType: 'step-output',
            versions: [versionTwo],
          },
        ],
        false,
        2,
      ),
    });

    renderPage();

    expect(await screen.findByText('Version 1')).toBeInTheDocument();
    expect(screen.getByText(/Showing 1 of 2 artifact versions/)).toBeInTheDocument();
    fireEvent.click(screen.getByText('Load older versions'));

    expect(await screen.findByText('Version 2')).toBeInTheDocument();
    expect(screen.getByText(/Showing 2 of 2 artifact versions/)).toBeInTheDocument();
    expect(screen.queryByText('Load older versions')).not.toBeInTheDocument();
  });

  it('opens a version and compares it with its parent', async () => {
    stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionOne, versionTwo],
        },
      ]),
      '/api/artifacts/outline/versions/2?projectId=project_1': versionDetail,
      [contentLink]: () =>
        new Response('{"title":"B"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      '/api/artifacts/outline/versions/1/content?projectId=project_1': () =>
        new Response('{"title":"A"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
    });

    renderPage();

    fireEvent.click(await screen.findByText('Version 2'));
    expect(await screen.findByText('outline@2')).toBeInTheDocument();
    expect(
      await screen.findByText(
        (_, element) =>
          element?.tagName === 'PRE' &&
          Boolean(element.textContent?.includes('"title": "B"')),
      ),
    ).toBeInTheDocument();
    fireEvent.click(screen.getByText('Compare versions'));

    const diff = await screen.findByRole('list', { name: 'Line diff' });
    expect(diff).toHaveTextContent('"title": "A"');
    expect(diff).toHaveTextContent('"title": "B"');
  });

  it('focuses and scrolls the selected artifact detail and keeps it in view on another selection', async () => {
    const versionOneLink =
      '/api/artifacts/outline/versions/1/content?projectId=project_1';
    stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionOne, versionTwo],
        },
      ]),
      '/api/artifacts/outline/versions/2?projectId=project_1': versionDetail,
      '/api/artifacts/outline/versions/1?projectId=project_1': {
        ...versionOne,
        parents: [],
        children: [],
        contentLink: versionOneLink,
        diffLink: null,
      },
      [contentLink]: () =>
        new Response('{"title":"B"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      [versionOneLink]: () =>
        new Response('{"title":"A"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
    });
    vi.stubGlobal(
      'matchMedia',
      vi.fn(() => ({ matches: false })),
    );
    const scrollIntoView = vi.fn();
    const original = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = scrollIntoView;
    try {
      renderPage();

      expect(await screen.findByText('Version 2')).toBeInTheDocument();
      expect(document.activeElement).toBe(document.body);
      expect(scrollIntoView).not.toHaveBeenCalled();

      fireEvent.click(screen.getByRole('button', { name: 'Version 2' }));
      const region = await screen.findByRole('region', {
        name: 'Artifact detail',
      });
      await waitFor(() => expect(region).toHaveFocus());
      expect(region).toHaveAttribute('tabindex', '-1');
      expect(scrollIntoView).toHaveBeenCalledWith({
        block: 'start',
        behavior: 'smooth',
      });
      expect(
        await screen.findByRole('heading', { name: 'outline@2' }),
      ).toBeInTheDocument();

      scrollIntoView.mockClear();
      fireEvent.click(screen.getByRole('button', { name: 'Version 1' }));
      await waitFor(() =>
        expect(scrollIntoView).toHaveBeenCalledWith({
          block: 'start',
          behavior: 'smooth',
        }),
      );
      expect(
        screen.getByRole('region', { name: 'Artifact detail' }),
      ).toBe(region);
      expect(document.activeElement).toBe(region);
      expect(
        await screen.findByRole('heading', { name: 'outline@1' }),
      ).toBeInTheDocument();

      await userEvent.tab();
      expect(screen.getByRole('link', { name: 'Download' })).toHaveFocus();
    } finally {
      if (original) {
        Element.prototype.scrollIntoView = original;
      } else {
        Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
      }
    }
  });

  it('clears project state when navigating to a project whose load fails', async () => {
    const base = stubFetch();
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      if (String(input).startsWith('/api/projects/project_2')) {
        return Promise.resolve(
          new Response(JSON.stringify({ error: 'Second project failed.' }), {
            status: 500,
            headers: {
              'Content-Type': 'application/json',
              'X-Request-Id': 'req_second',
            },
          }),
        );
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/projects/project_1']}>
        <Routes>
          <Route path="/projects/:projectId" element={<ProjectSwitcher />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(await screen.findByText('First project')).toBeInTheDocument();
    expect(await screen.findByText('run_inside')).toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Next project' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Second project failed.');
    expect(alert).toHaveTextContent('req_second');
    expect(screen.queryByText('First project')).not.toBeInTheDocument();
    expect(screen.queryByText('run_inside')).not.toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Approvals' })).not.toBeInTheDocument();
  });

  it('clears an old project action error when navigating to another project', async () => {
    stubFetch({
      '/api/projects/project_1/archive': new Response(
        JSON.stringify({ error: 'Archive failed.' }),
        {
          status: 500,
          headers: {
            'Content-Type': 'application/json',
            'X-Request-Id': 'req_archive',
          },
        },
      ),
      '/api/projects/project_2': {
        ...detail,
        projectId: 'project_2',
        name: 'Second project',
      },
      '/api/projects/project_2/runs?limit=200&offset=0': [],
      '/api/projects/project_2/approvals': [],
      '/api/projects/project_2/artifacts?limit=200&offset=0': page([]),
    });

    render(
      <MemoryRouter initialEntries={['/projects/project_1']}>
        <Routes>
          <Route path="/projects/:projectId" element={<ProjectSwitcher />} />
        </Routes>
      </MemoryRouter>,
    );

    fireEvent.click(await screen.findByRole('button', { name: 'Archive project' }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Archive failed.');
    expect(alert).toHaveTextContent('req_archive');

    fireEvent.click(screen.getByRole('button', { name: 'Next project' }));
    expect(await screen.findByRole('heading', { name: 'Second project' })).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect(screen.queryByText('First project')).not.toBeInTheDocument();
  });

  it('keeps new project controls usable when navigating during an archive request', async () => {
    let resolveArchive: ((value: Response) => void) | undefined;
    const base = stubFetch({
      '/api/projects/project_2': {
        ...detail,
        projectId: 'project_2',
        name: 'Second project',
      },
      '/api/projects/project_2/runs?limit=200&offset=0': [],
      '/api/projects/project_2/approvals': [],
      '/api/projects/project_2/artifacts?limit=200&offset=0': page([]),
    });
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) === '/api/projects/project_1/archive' && init?.method === 'POST') {
        return new Promise<Response>((resolve) => {
          resolveArchive = resolve;
        });
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/projects/project_1']}>
        <Routes>
          <Route path="/projects/:projectId" element={<ProjectSwitcher />} />
        </Routes>
      </MemoryRouter>,
    );

    fireEvent.click(await screen.findByRole('button', { name: 'Archive project' }));
    expect(await screen.findByRole('button', { name: 'Archiving…' })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Next project' }));

    expect(
      await screen.findByRole('heading', { name: 'Second project' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Archive project' })).toBeEnabled();
    expect(
      await screen.findByRole('button', { name: 'Export project' }),
    ).toBeEnabled();

    await act(async () => {
      resolveArchive?.(reply({ ...detail, status: 'archived' }));
    });
    expect(screen.getByRole('button', { name: 'Archive project' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Restore project' })).not.toBeInTheDocument();
  });

  it('lets a read/run paired device export but not archive or restore', async () => {
    stubFetch({
      '/api/auth/me': {
        mode: 'Network',
        actor: 'tablet',
        scopes: ['read', 'run'],
        kind: 'device',
      },
    });

    renderPage();

    expect(await screen.findByRole('button', { name: 'Export project' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Archive project' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Restore project' })).not.toBeInTheDocument();
    expect(screen.getByText(/Archiving and restoring need admin access/)).toBeInTheDocument();
  });

  it('uses project permissions instead of the derived admin scope for archive controls', async () => {
    stubFetch({
      '/api/auth/me': {
        mode: 'Network',
        actor: 'contributor',
        scopes: ['read', 'run', 'admin'],
        permissions: [
          'project.read',
          'project.export',
          'artifact.read',
          'workflow.read',
          'project.connections.manage',
        ],
        kind: 'human',
      },
    });

    renderPage();

    expect(await screen.findByRole('button', { name: 'Export project' })).toBeEnabled();
    expect(screen.queryByRole('button', { name: 'Archive project' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Restore project' })).not.toBeInTheDocument();
    expect(
      screen.getByText(
        'Archiving and restoring needs the project.archive permission.',
      ),
    ).toBeInTheDocument();
  });

  it('hides archive controls when the credential lacks the admin scope', async () => {
    stubFetch({
      '/api/auth/me': {
        mode: 'Network',
        actor: 'readonly',
        scopes: ['read'],
        permissions: ['project.read', 'project.archive'],
        kind: 'token',
      },
    });

    renderPage();

    expect(
      await screen.findByRole('heading', { name: 'First project' }),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Archive project' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Restore project' })).not.toBeInTheDocument();
    expect(screen.getByText(/Archiving and restoring need admin access/)).toBeInTheDocument();
  });

  it('hides empty project sections when the project load fails', async () => {
    stubFetch({
      '/api/projects/project_1': new Response(
        JSON.stringify({ error: 'Project failed.' }),
        {
          status: 500,
          headers: {
            'Content-Type': 'application/json',
            'X-Request-Id': 'req_project',
          },
        },
      ),
    });

    renderPage();

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Project failed.');
    expect(alert).toHaveTextContent('req_project');
    expect(screen.queryByText('No approvals are waiting.')).not.toBeInTheDocument();
    expect(screen.queryByText(/No runs in this project yet/)).not.toBeInTheDocument();
    expect(screen.queryByText(/No artifacts yet/)).not.toBeInTheDocument();
  });

  it('retries a failed export from the error notice', async () => {
    const base = stubFetch();
    let fail = true;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) === '/api/projects/project_1/exports' && init?.method === 'POST') {
        if (fail) {
          fail = false;
          return Promise.resolve(
            reply({ error: 'Export failed.' }, 500, { 'X-Request-Id': 'req_export' }),
          );
        }
        return Promise.resolve(
          reply({
            exportId: 'export-1',
            projectId: 'project_1',
            fileName: 'first-project.md',
            mediaType: 'text/markdown',
            sizeBytes: 12,
            createdAt: '2026-12-14T00:00:00Z',
            downloadUrl: '/api/exports/export-1',
          }),
        );
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);
    renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Export project' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Export failed.');
    expect(alert).toHaveTextContent('req_export');
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));

    expect(await screen.findByText('Export completed')).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(
        ([url]) => String(url) === '/api/projects/project_1/exports',
      ),
    ).toHaveLength(2);
  });

  it('retries an archive error that has no blocking runs', async () => {
    const base = stubFetch();
    let fail = true;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) === '/api/projects/project_1/archive' && init?.method === 'POST') {
        if (fail) {
          fail = false;
          return Promise.resolve(
            reply({ error: 'Archive failed.' }, 500, { 'X-Request-Id': 'req_archive' }),
          );
        }
        return Promise.resolve(reply({ ...detail, status: 'archived' }));
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Archive project' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Archive failed.');
    expect(alert).toHaveTextContent('req_archive');
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(
      await screen.findByRole('button', { name: 'Restore project' }),
    ).toBeInTheDocument();
  });

  it('retries failed artifact detail and diff requests', async () => {
    const base = stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionOne, versionTwo],
        },
      ]),
      [contentLink]: () =>
        new Response('{"title":"B"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
    });
    let failDetail = true;
    let failDiff = true;
    const baselineContent =
      '/api/artifacts/outline/versions/1/content?projectId=project_1';
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/artifacts/outline/versions/2?projectId=project_1') {
        if (failDetail) {
          failDetail = false;
          return Promise.resolve(
            reply({ error: 'Detail failed.' }, 500, { 'X-Request-Id': 'req_detail' }),
          );
        }
        return Promise.resolve(reply(versionDetail));
      }
      if (url === baselineContent) {
        if (failDiff) {
          failDiff = false;
          return Promise.resolve(
            reply({ error: 'Diff failed.' }, 500, { 'X-Request-Id': 'req_diff' }),
          );
        }
        return Promise.resolve(
          new Response('{"title":"A"}', {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
          }),
        );
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();
    fireEvent.click(await screen.findByText('Version 2'));

    const detailAlert = await screen.findByRole('alert');
    expect(detailAlert).toHaveTextContent('Detail failed.');
    expect(detailAlert).toHaveTextContent('req_detail');
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('outline@2')).toBeInTheDocument();

    fireEvent.click(screen.getByRole('button', { name: 'Compare versions' }));
    const diffAlert = await screen.findByRole('alert');
    expect(diffAlert).toHaveTextContent('Diff failed.');
    expect(diffAlert).toHaveTextContent('req_diff');
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    const diff = await screen.findByRole('list', { name: 'Line diff' });
    expect(diff).toHaveTextContent('"title": "A"');
    expect(diff).toHaveTextContent('"title": "B"');
  });

  it('shows a preview error and retries the content request', async () => {
    const base = stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionTwo],
        },
      ]),
      '/api/artifacts/outline/versions/2?projectId=project_1': versionDetail,
    });
    let failPreview = true;
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      if (String(input) === contentLink) {
        if (failPreview) {
          failPreview = false;
          return Promise.resolve(
            reply({ error: 'Preview failed.' }, 500, { 'X-Request-Id': 'req_preview' }),
          );
        }
        return Promise.resolve(
          new Response('{"title":"B"}', {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
          }),
        );
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();
    fireEvent.click(await screen.findByText('Version 2'));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Preview failed.');
    expect(alert).toHaveTextContent('req_preview');
    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(
      await screen.findByText(
        (_, element) =>
          element?.tagName === 'PRE' &&
          Boolean(element.textContent?.includes('"title": "B"')),
      ),
    ).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(([url]) => String(url) === contentLink),
    ).toHaveLength(2);
  });

  it('shows the project sections in order with empty uploads', async () => {
    stubFetch();

    renderPage();

    expect(await screen.findByRole('heading', { name: 'Overview' })).toBeInTheDocument();
    expect(await screen.findByText('Export gate: Ready')).toBeInTheDocument();
    const headings = screen
      .getAllByRole('heading', { level: 2 })
      .map((heading) => heading.textContent);
    expect(headings).toEqual([
      'Overview',
      'Connections',
      'Uploads',
      'Runs',
      'Approvals',
      'Deliverables',
      'Export',
      'QA review',
      'Reports',
      'Artifacts',
    ]);
    expect(
      screen.getByRole('link', { name: 'Open project reports' }),
    ).toHaveAttribute(
      'href',
      `/projects/${encodeURIComponent('project_1')}#project-reports`,
    );
    expect(await screen.findByText('No files uploaded yet.')).toBeInTheDocument();
  });

  it('edits the project name and description with its ETag', async () => {
    const updated = {
      ...detail,
      name: 'Renamed project',
      description: 'A new description.',
      updatedAt: '2026-12-14T00:00:00Z',
    };
    let reads = 0;
    const base = stubFetch();
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/projects/project_1' && (!init || !init.method)) {
        reads += 1;
        return Promise.resolve(reply(detail, 200, { ETag: '"project_1-a"' }));
      }
      if (url === '/api/projects/project_1' && init?.method === 'PATCH') {
        return Promise.resolve(
          reply(updated, 200, { ETag: '"project_1-b"' }),
        );
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    const name = (await screen.findByLabelText('Name')) as HTMLInputElement;
    expect(name.value).toBe('First project');
    fireEvent.change(name, { target: { value: '  Renamed project  ' } });
    fireEvent.change(screen.getByLabelText('Description'), {
      target: { value: '  A new description.  ' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    expect(await screen.findByText('Project saved.')).toBeInTheDocument();
    expect(
      await screen.findByRole('heading', { name: 'Renamed project' }),
    ).toBeInTheDocument();
    const patch = fetchMock.mock.calls.find(
      ([url, init]) =>
        String(url) === '/api/projects/project_1' && init?.method === 'PATCH',
    );
    expect(patch?.[1]?.headers).toEqual(
      expect.objectContaining({ 'If-Match': '"project_1-a"' }),
    );
    expect(patch?.[1]?.body).toContain('"name":"Renamed project"');
    expect(patch?.[1]?.body).toContain('"description":"A new description."');
    expect(reads).toBe(1);
  });

  it('shows a stale edit conflict and reloads the project', async () => {
    const serverProject = {
      ...detail,
      name: 'Changed elsewhere',
      updatedAt: '2026-12-14T00:00:00Z',
    };
    let reads = 0;
    let patches = 0;
    const base = stubFetch();
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/projects/project_1' && (!init || !init.method)) {
          reads += 1;
          return Promise.resolve(
            reply(reads === 1 ? detail : serverProject, 200, {
              ETag: reads === 1 ? '"project_1-old"' : '"project_1-new"',
            }),
          );
        }
        if (url === '/api/projects/project_1' && init?.method === 'PATCH') {
          patches += 1;
          return Promise.resolve(
            reply(
              {
                error: 'The project changed since you read it. Reload and try again.',
              },
              412,
              { 'X-Request-Id': 'req_conflict' },
            ),
          );
        }
        return base(input);
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    const name = (await screen.findByLabelText('Name')) as HTMLInputElement;
    fireEvent.change(name, { target: { value: 'Local name' } });
    fireEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('changed since you opened it');
    expect(alert).toHaveTextContent('req_conflict');
    expect(patches).toBe(1);
    fireEvent.click(screen.getByRole('button', { name: 'Reload project' }));

    expect(
      await screen.findByRole('heading', { name: 'Changed elsewhere' }),
    ).toBeInTheDocument();
    await waitFor(() => expect(reads).toBe(2));
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
    expect((screen.getByLabelText('Name') as HTMLInputElement).value).toBe(
      'Changed elsewhere',
    );
  });

  it('sends If-Match for archive and guards duplicate clicks', async () => {
    let resolveArchive: ((value: Response) => void) | undefined;
    const base = stubFetch();
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/projects/project_1' && (!init || !init.method)) {
          return Promise.resolve(
            reply(detail, 200, { ETag: '"project_1-a"' }),
          );
        }
        if (url === '/api/projects/project_1/archive') {
          return new Promise<Response>((resolve) => {
            resolveArchive = resolve;
          });
        }
        return base(input);
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    const archive = await screen.findByRole('button', { name: 'Archive project' });
    fireEvent.click(archive);
    expect(await screen.findByRole('button', { name: 'Archiving…' })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Archiving…' }));

    const archiveCalls = fetchMock.mock.calls.filter(
      ([url, init]) =>
        String(url) === '/api/projects/project_1/archive' &&
        init?.method === 'POST',
    );
    expect(archiveCalls).toHaveLength(1);
    expect(archiveCalls[0][1]?.headers).toEqual(
      expect.objectContaining({ 'If-Match': '"project_1-a"' }),
    );

    await act(async () => {
      resolveArchive?.(
        reply({ ...detail, status: 'archived' }, 200, {
          ETag: '"project_1-b"',
        }),
      );
    });
    expect(
      await screen.findByRole('button', { name: 'Restore project' }),
    ).toBeInTheDocument();
  });

  it('sends If-Match for restore and guards duplicate clicks', async () => {
    let resolveRestore: ((value: Response) => void) | undefined;
    const base = stubFetch();
    const archived = { ...detail, status: 'archived' };
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/projects/project_1' && (!init || !init.method)) {
          return Promise.resolve(
            reply(archived, 200, { ETag: '"project_1-a"' }),
          );
        }
        if (url === '/api/projects/project_1/restore') {
          return new Promise<Response>((resolve) => {
            resolveRestore = resolve;
          });
        }
        return base(input);
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    const restore = await screen.findByRole('button', { name: 'Restore project' });
    fireEvent.click(restore);
    expect(await screen.findByRole('button', { name: 'Restoring…' })).toBeDisabled();
    fireEvent.click(screen.getByRole('button', { name: 'Restoring…' }));

    const restoreCalls = fetchMock.mock.calls.filter(
      ([url, init]) =>
        String(url) === '/api/projects/project_1/restore' &&
        init?.method === 'POST',
    );
    expect(restoreCalls).toHaveLength(1);
    expect(restoreCalls[0][1]?.headers).toEqual(
      expect.objectContaining({ 'If-Match': '"project_1-a"' }),
    );

    await act(async () => {
      resolveRestore?.(
        reply(detail, 200, { ETag: '"project_1-b"' }),
      );
    });
    expect(
      await screen.findByRole('button', { name: 'Archive project' }),
    ).toBeInTheDocument();
  });

  it('shows a stale archive conflict with a reload action', async () => {
    let reads = 0;
    const base = stubFetch();
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/projects/project_1' && (!init || !init.method)) {
          reads += 1;
          return Promise.resolve(
            reply(reads === 1 ? detail : { ...detail, name: 'Server project' }, 200, {
              ETag: reads === 1 ? '"project_1-a"' : '"project_1-b"',
            }),
          );
        }
        if (url === '/api/projects/project_1/archive') {
          return Promise.resolve(
            reply({ error: 'The project changed since you read it.' }, 412, {
              'X-Request-Id': 'req_stale_archive',
            }),
          );
        }
        return base(input);
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPage();
    fireEvent.click(
      await screen.findByRole('button', { name: 'Archive project' }),
    );

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('changed since you opened it');
    fireEvent.click(screen.getByRole('button', { name: 'Reload project' }));
    expect(
      await screen.findByRole('heading', { name: 'Server project' }),
    ).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.queryByRole('alert')).not.toBeInTheDocument(),
    );
  });

  it('shows uploaded files without filesystem paths', async () => {
    stubFetch({
      [artifactsUrl]: page(
        [
          {
            artifactId: 'a'.repeat(64),
            artifactType: 'upload',
            versions: [
              {
                ...versionOne,
                artifactId: 'a'.repeat(64),
                artifactType: 'upload',
                runId: 'a'.repeat(64),
                stepId: '',
                attempt: 0,
                mediaType: 'text/markdown',
                byteLength: 2048,
                contentHash: 'a'.repeat(64),
                fileName: 'brief.md',
              },
            ],
          },
          {
            artifactId: 'outline',
            artifactType: 'step-output',
            versions: [versionOne],
          },
        ],
        false,
        2,
      ),
    });

    renderPage();

    expect(await screen.findByText('brief.md')).toBeInTheDocument();
    expect(screen.getByText(/text\/markdown · 2\.0 KiB/)).toBeInTheDocument();
    expect(
      screen.getByRole('link', { name: 'Download' }).getAttribute('href'),
    ).toBe(`/api/projects/project_1/uploads/${'a'.repeat(64)}`);
    expect(
      screen
        .getByRole('link', { name: 'Use in run inputs' })
        .getAttribute('href'),
    ).toBe(`/?project=project_1&upload=${'a'.repeat(64)}`);
    expect(screen.getByText(/Showing 1 of 1 artifact versions/)).toBeInTheDocument();
    expect(document.body.textContent).not.toMatch(/[A-Za-z]:\\|\/home\//);
  });

  it('offers run inputs for image uploads on active projects', async () => {
    stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'c'.repeat(64),
          artifactType: 'upload',
          versions: [
            {
              ...versionOne,
              artifactId: 'c'.repeat(64),
              artifactType: 'upload',
              runId: '',
              stepId: '',
              attempt: 0,
              mediaType: 'image/png',
              byteLength: 512,
              contentHash: 'c'.repeat(64),
              fileName: 'cover.png',
            },
          ],
        },
      ]),
    });

    renderPage();

    expect(await screen.findByText('cover.png')).toBeInTheDocument();
    expect(
      screen.getByRole('link', { name: 'Download' }).getAttribute('href'),
    ).toBe(`/api/projects/project_1/uploads/${'c'.repeat(64)}`);
    expect(
      screen
        .getByRole('link', { name: 'Use in run inputs' })
        .getAttribute('href'),
    ).toBe(`/?project=project_1&upload=${'c'.repeat(64)}`);
  });

  it('does not offer run input links for an archived project upload', async () => {
    const id = 'd'.repeat(64);
    stubFetch({
      '/api/projects/project_1': { ...detail, status: 'archived' },
      [artifactsUrl]: page([
        {
          artifactId: id,
          artifactType: 'upload',
          versions: [
            {
              ...versionOne,
              artifactId: id,
              artifactType: 'upload',
              runId: '',
              stepId: '',
              attempt: 0,
              mediaType: 'text/markdown',
              byteLength: 7,
              contentHash: id,
              fileName: 'brief.md',
            },
          ],
        },
      ]),
    });

    renderPage();

    expect(await screen.findByText('brief.md')).toBeInTheDocument();
    expect(
      screen.queryByRole('link', { name: 'Use in run inputs' }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByText(/Restore the project to use files in runs/),
    ).toBeInTheDocument();
  });

  it('keeps an unsaved edit draft when the project reloads', async () => {
    let resolveArchive: ((value: Response) => void) | undefined;
    const base = stubFetch();
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/projects/project_1' && (!init || !init.method)) {
          return Promise.resolve(
            reply(detail, 200, { ETag: '"project_1-a"' }),
          );
        }
        if (url === '/api/projects/project_1/archive') {
          return new Promise<Response>((resolve) => {
            resolveArchive = resolve;
          });
        }
        return base(input);
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    const description = (await screen.findByLabelText(
      'Description',
    )) as HTMLTextAreaElement;
    fireEvent.change(description, { target: { value: 'My unsaved draft.' } });
    fireEvent.click(screen.getByRole('button', { name: 'Archive project' }));
    await act(async () => {
      resolveArchive?.(
        reply(
          { ...detail, status: 'archived', updatedAt: '2026-12-14T00:00:00Z' },
          200,
          { ETag: '"project_1-b"' },
        ),
      );
    });

    expect(
      await screen.findByRole('button', { name: 'Restore project' }),
    ).toBeInTheDocument();
    expect(
      (screen.getByLabelText('Description') as HTMLTextAreaElement).value,
    ).toBe('My unsaved draft.');
  });

  it('uploads a file, shows progress, and retries a server refusal', async () => {
    const upload = {
      artifactId: 'b'.repeat(64),
      fileName: 'brief.md',
      sizeBytes: 7,
      contentType: 'text/markdown',
    };
    let uploads = 0;
    let resolveUpload: ((value: Response) => void) | undefined;
    const base = stubFetch();
    const fetchMock = vi.fn(
      (input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url === '/api/projects/project_1/uploads' && init?.method === 'POST') {
          uploads += 1;
          if (uploads === 1) {
            return new Promise<Response>((resolve) => {
              resolveUpload = resolve;
            });
          }
          return Promise.resolve(reply(upload, 201));
        }
        return base(input);
      },
    );
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    const input = (await screen.findByLabelText('Choose file')) as HTMLInputElement;
    const file = new File(['# Brief'], '../../owner/brief.md', {
      type: 'text/markdown',
    });
    fireEvent.change(input, { target: { files: [file] } });

    expect(
      await screen.findByText(/Selected: brief\.md · text\/markdown · 7 B/),
    ).toBeInTheDocument();
    expect(screen.queryByText(/owner/)).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole('button', { name: 'Upload file' }));
    expect(
      await screen.findByRole('button', { name: 'Uploading…' }),
    ).toBeDisabled();

    await act(async () => {
      resolveUpload?.(
        reply(
          { error: 'The file type \'.exe\' is not allowed.' },
          415,
          { 'X-Request-Id': 'req_upload' },
        ),
      );
    });
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('not allowed');
    expect(alert).toHaveTextContent('req_upload');
    expect(uploads).toBe(1);

    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByText('Uploaded brief.md')).toBeInTheDocument();
    expect(screen.getAllByText(/text\/markdown · 7 B/).length).toBeGreaterThan(0);
    expect(screen.getAllByText(upload.artifactId).length).toBeGreaterThan(0);
    const useLinks = screen.getAllByRole('link', { name: 'Use in run inputs' });
    expect(useLinks.length).toBeGreaterThan(0);
    expect(useLinks[0].getAttribute('href')).toBe(
      `/?project=project_1&upload=${upload.artifactId}`,
    );
    expect(uploads).toBe(2);
    expect(document.body.textContent).not.toContain('owner');
  });

  it('uses the host upload limit from settings before sending', async () => {
    const fetchMock = stubFetch({
      '/api/settings': { maxUploadBytes: 1024 },
    });
    renderPage();

    expect(
      await screen.findByText(/Maximum size: 1\.0 KiB/),
    ).toBeInTheDocument();
    const input = (await screen.findByLabelText('Choose file')) as HTMLInputElement;
    const file = new File(['x'.repeat(2048)], 'brief.md', {
      type: 'text/markdown',
    });
    fireEvent.change(input, { target: { files: [file] } });
    fireEvent.click(screen.getByRole('button', { name: 'Upload file' }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'larger than 1.0 KiB',
    );
    expect(
      fetchMock.mock.calls.filter(
        ([url]) => String(url) === '/api/projects/project_1/uploads',
      ),
    ).toHaveLength(0);
  });

  it('refuses an unsupported upload type and a too-large file before sending', async () => {
    const fetchMock = stubFetch();
    renderPage();

    const input = (await screen.findByLabelText('Choose file')) as HTMLInputElement;
    fireEvent.change(input, {
      target: {
        files: [new File(['x'], 'tool.exe', { type: 'application/octet-stream' })],
      },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Upload file' }));
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'This file type is not supported',
    );

    const big = new File(['x'], 'big.md', { type: 'text/markdown' });
    Object.defineProperty(big, 'size', { value: 26 * 1024 * 1024 });
    fireEvent.change(input, { target: { files: [big] } });
    fireEvent.click(screen.getByRole('button', { name: 'Upload file' }));
    expect(await screen.findByRole('alert')).toHaveTextContent(
      'larger than 25 MiB',
    );
    expect(
      fetchMock.mock.calls.filter(
        ([url]) => String(url) === '/api/projects/project_1/uploads',
      ),
    ).toHaveLength(0);
  });

  it('hides edit and upload controls without run scope', async () => {
    stubFetch({
      '/api/auth/me': {
        mode: 'Network',
        actor: 'reader',
        scopes: ['read'],
        kind: 'device',
      },
    });
    renderPage();

    expect(await screen.findByRole('heading', { name: 'Overview' })).toBeInTheDocument();
    await waitFor(() =>
      expect(screen.getByText(/Uploading files needs run access/)).toBeInTheDocument(),
    );
    expect(screen.queryByLabelText('Name')).not.toBeInTheDocument();
    expect(screen.queryByLabelText('Choose file')).not.toBeInTheDocument();
  });

  it('says when the first version has no parent', async () => {
    stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionOne],
        },
      ]),
      '/api/artifacts/outline/versions/1?projectId=project_1': {
        ...versionOne,
        parents: [],
        children: [],
        contentLink: '/api/artifacts/outline/versions/1/content?projectId=project_1',
        diffLink: null,
      },
    });

    renderPage();

    fireEvent.click(await screen.findByText('Version 1'));
    expect(
      await screen.findByText(/This is the first version/),
    ).toBeInTheDocument();
    expect(screen.queryByText('Compare with parent')).not.toBeInTheDocument();
  });

  it('shows QA status, reports and blocker links to artifact versions', async () => {
    const blocker = {
      code: 'artifact-not-approved',
      artifactId: 'outline',
      version: 2,
      message: "Artifact 'outline@2' has no decision.",
    };
    stubFetch({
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
        reports: [
          {
            reportId: 'qa_report_1',
            projectId: 'project_1',
            summary: {
              artifactFamilies: 1,
              approved: 0,
              rejected: 0,
              pending: 1,
              blockers: [blocker],
            },
            createdAt: '2026-12-14T00:00:00Z',
          },
        ],
        latestReview: {
          reviewId: 'qa_review_1',
          decision: 'changes_requested',
          note: 'Please tighten the outline.',
          actor: 'sam',
          createdAt: '2026-12-14T00:00:00Z',
        },
        latestCalibration: {
          calibrationId: 'qa_cal_1',
          value: 0.8,
          actor: 'sam',
          createdAt: '2026-12-14T00:00:00Z',
        },
      },
    });

    renderPage();

    expect(
      await screen.findByRole('heading', { name: 'QA review' }),
    ).toBeInTheDocument();
    expect(await screen.findByText('Export gate: Blocked')).toBeInTheDocument();
    expect(
      screen.getByText(/The QA gate is open\. Project export is blocked/),
    ).toBeInTheDocument();
    expect(
      screen.getAllByText("Artifact 'outline@2' has no decision.").length,
    ).toBeGreaterThan(0);
    const links = screen.getAllByRole('link', { name: 'Open outline@2' });
    expect(links.length).toBeGreaterThan(0);
    for (const link of links) {
      expect(link).toHaveAttribute(
        'href',
        '/artifacts?project=project_1&artifact=outline&version=2',
      );
    }
    expect(screen.getByText(/1 artifact family: 0 approved/)).toBeInTheDocument();
    expect(screen.getByText('qa_report_1')).toBeInTheDocument();
    expect(screen.getByText('Changes requested')).toBeInTheDocument();
    expect(screen.getAllByText(/by sam/).length).toBeGreaterThan(0);
    expect(
      screen.getByText(/Calibration 0\.8 by sam/),
    ).toBeInTheDocument();
  });

  it('runs and stores a QA report', async () => {
    const report = {
      reportId: 'qa_report_new',
      projectId: 'project_1',
      summary: {
        artifactFamilies: 1,
        approved: 0,
        rejected: 0,
        pending: 1,
        blockers: [],
      },
      createdAt: '2026-12-14T00:00:00Z',
    };
    let reported = false;
    const base = stubFetch();
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/projects/project_1/qa/status') {
        return Promise.resolve(
          reply({
            projectId: 'project_1',
            gate: { ready: true, blockers: [] },
            summary: {
              artifactFamilies: 1,
              approved: 0,
              rejected: 0,
              pending: 1,
              blockers: [],
            },
            reports: reported ? [report] : [],
          }),
        );
      }
      if (
        url === '/api/projects/project_1/qa/reports' &&
        init?.method === 'POST'
      ) {
        reported = true;
        return Promise.resolve(reply(report, 201));
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();

    fireEvent.click(
      await screen.findByRole('button', { name: 'Run QA report' }),
    );

    expect(await screen.findByText('QA report saved.')).toBeInTheDocument();
    expect(await screen.findByText('qa_report_new')).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(
        ([url, init]) =>
          String(url) === '/api/projects/project_1/qa/reports' &&
          init?.method === 'POST',
      ),
    ).toBe(true);
  });

  it('names QA gate blockers when export is blocked', async () => {
    stubFetch({
      '/api/projects/project_1/exports': new Response(
        JSON.stringify({
          error: 'The review gate is open: outline v1 not approved.',
          blockers: [
            {
              code: 'artifact-not-approved',
              artifactId: 'outline',
              version: 1,
              message: "Artifact 'outline@1' has no decision.",
            },
          ],
        }),
        {
          status: 409,
          headers: {
            'Content-Type': 'application/json',
            'X-Request-Id': 'req_export_gate',
          },
        },
      ),
    });

    renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Export project' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Export blocked by the QA gate');
    expect(alert).toHaveTextContent('The review gate is open');
    expect(alert).toHaveTextContent("Artifact 'outline@1' has no decision.");
    expect(alert).toHaveTextContent('req_export_gate');
    expect(
      screen.getByRole('link', { name: 'Open outline@1' }),
    ).toHaveAttribute(
      'href',
      '/artifacts?project=project_1&artifact=outline&version=1',
    );
  });

  it('clears a failed review refresh error when artifacts reload', async () => {
    const detailLink =
      '/api/artifacts/outline/versions/1/content?projectId=project_1';
    const outlinePage = page([
      {
        artifactId: 'outline',
        artifactType: 'step-output',
        versions: [versionOne],
      },
    ]);
    const decision = {
      artifactId: 'outline',
      version: 1,
      decision: 'approved',
      comment: null,
      actor: 'owner',
      decidedAt: '2026-12-14T00:00:00Z',
    };
    const base = stubFetch({
      [artifactsUrl]: outlinePage,
      '/api/artifacts/outline/versions/1?projectId=project_1': {
        ...versionOne,
        parents: [],
        children: [],
        contentLink: detailLink,
        diffLink: null,
      },
      [detailLink]: () =>
        new Response('{"title":"A"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
    });
    let artifactReads = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === artifactsUrl && (!init || !init.method)) {
        artifactReads += 1;
        if (artifactReads === 2) {
          return Promise.resolve(
            reply(
              { error: 'Artifact refresh failed.' },
              500,
              { 'X-Request-Id': 'req_refresh' },
            ),
          );
        }
        return Promise.resolve(reply(outlinePage));
      }
      if (
        url ===
          '/api/artifacts/outline/versions/1/decision?projectId=project_1' &&
        init?.method === 'POST'
      ) {
        return Promise.resolve(reply(decision));
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage();
    fireEvent.click(await screen.findByText('Version 1'));
    expect(
      await screen.findByRole('heading', { name: 'outline@1' }),
    ).toBeInTheDocument();
    fireEvent.click(screen.getByLabelText('Approve'));
    fireEvent.click(screen.getByRole('button', { name: 'Record decision' }));
    fireEvent.click(screen.getByRole('button', { name: 'Approve artifact' }));

    expect(
      await screen.findByText('Artifact version approved.'),
    ).toBeInTheDocument();
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Artifact refresh failed.');
    expect(alert).toHaveTextContent('req_refresh');
    expect(artifactReads).toBe(2);

    fireEvent.click(screen.getByRole('button', { name: 'Try again' }));
    await waitFor(() =>
      expect(screen.queryByRole('alert')).not.toBeInTheDocument(),
    );
    expect(artifactReads).toBe(3);
  });

  it('provides section links for every project section and focuses the target heading', async () => {
    vi.stubGlobal('fetch', stubFetch());
    vi.stubGlobal(
      'matchMedia',
      vi.fn(() => ({ matches: true })),
    );
    const scrollIntoView = vi.fn();
    const original = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = scrollIntoView;
    try {
      renderPage();

      const nav = await screen.findByRole('navigation', {
        name: 'Project sections',
      });
      const sections = [
        ['Overview', 'project-overview'],
        ['Connections', 'project-connections'],
        ['Uploads', 'project-uploads'],
        ['Runs', 'project-runs'],
        ['Approvals', 'project-approvals'],
        ['Deliverables', 'project-deliverables'],
        ['Export', 'project-export-heading'],
        ['QA review', 'project-qa'],
        ['Reports', 'project-reports'],
        ['Artifacts', 'project-artifacts'],
      ] as const;
      expect(within(nav).getAllByRole('link')).toHaveLength(sections.length);
      for (const [label, id] of sections) {
        expect(within(nav).getByRole('link', { name: label })).toHaveAttribute(
          'href',
          `#${id}`,
        );
        expect(document.getElementById(id)).toHaveAttribute('tabindex', '-1');
      }

      await userEvent.click(
        within(nav).getByRole('link', { name: 'Artifacts' }),
      );
      expect(screen.getByRole('heading', { name: 'Artifacts' })).toHaveFocus();
      expect(scrollIntoView).toHaveBeenCalledWith({
        block: 'start',
        behavior: 'auto',
      });
    } finally {
      if (original) {
        Element.prototype.scrollIntoView = original;
      } else {
        Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
      }
    }
  });
});
