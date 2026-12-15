import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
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
  episodeId: null,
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

function stubFetch(extra: Record<string, unknown> = {}) {
  const fetchMock = vi.fn((input: RequestInfo | URL) => {
    const url = String(input);
    if (url in extra) {
      const value = extra[url];
      return Promise.resolve(
        value instanceof Response ? value : reply(value),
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
    if (url === '/api/projects/project_1/runs?limit=200') {
      return Promise.resolve(reply([run]));
    }
    if (url === artifactsUrl) {
      return Promise.resolve(reply(page([])));
    }
    return Promise.resolve(reply({ error: 'not found' }, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

afterEach(() => vi.unstubAllGlobals());

describe('ProjectPage', () => {
  it('uses the project run route', async () => {
    const fetchMock = stubFetch();

    renderPage();

    expect(await screen.findByText('First project')).toBeInTheDocument();
    expect(await screen.findByText('run_inside')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/projects/project_1/runs?limit=200',
      expect.anything(),
    );
  });

  it('exports the project and starts the download', async () => {
    const fetchMock = stubFetch({
      '/api/projects/project_1/exports': {
        exportId: 'export-1',
        projectId: 'project_1',
        fileName: 'first-project.md',
        mediaType: 'text/markdown',
        sizeBytes: 12,
        createdAt: '2026-12-14T00:00:00Z',
        downloadUrl: '/api/exports/export-1',
      },
    });
    const click = vi
      .spyOn(HTMLAnchorElement.prototype, 'click')
      .mockImplementation(() => {});

    renderPage();
    fireEvent.click(await screen.findByRole('button', { name: 'Export project' }));

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/projects/project_1/exports',
        expect.objectContaining({ method: 'POST' }),
      ),
    );
    expect(click).toHaveBeenCalled();
    click.mockRestore();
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
          episodeId: null,
          versions: [versionOne, versionTwo],
        },
        {
          artifactId: 'draft',
          artifactType: 'step-output',
          episodeId: null,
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
            episodeId: null,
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
            episodeId: null,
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
          episodeId: null,
          versions: [versionOne, versionTwo],
        },
      ]),
      '/api/artifacts/outline/versions/2?projectId=project_1': versionDetail,
      [contentLink]: new Response('{"title":"B"}', {
        status: 200,
        headers: { 'Content-Type': 'application/json' },
      }),
      '/api/artifacts/outline/versions/2/diff?projectId=project_1': {
        artifactId: 'outline',
        version: 2,
        parent: { artifactId: 'outline', version: 1, role: 'primary' },
        changes: [{ path: '$.title', before: '"A"', after: '"B"' }],
      },
    });

    renderPage();

    fireEvent.click(await screen.findByText('Version 2'));
    expect(await screen.findByText('outline@2')).toBeInTheDocument();
    expect(await screen.findByText('{"title":"B"}')).toBeInTheDocument();
    fireEvent.click(screen.getByText('Compare with parent'));

    expect(await screen.findByText('$.title')).toBeInTheDocument();
    expect(screen.getByText('"A"')).toBeInTheDocument();
    expect(screen.getByText('"B"')).toBeInTheDocument();
  });

  it('says when the first version has no parent', async () => {
    stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          episodeId: null,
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
});
