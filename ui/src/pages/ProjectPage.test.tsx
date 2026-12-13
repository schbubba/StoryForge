import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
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
    if (url === '/api/projects/project_1') {
      return Promise.resolve(reply(detail));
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
