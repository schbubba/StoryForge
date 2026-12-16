import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { ArtifactsPage } from './ArtifactsPage';

const project = {
  projectId: 'project_1',
  name: 'First project',
  description: 'One body of work.',
  status: 'active',
  createdAt: '2026-12-13T00:00:00Z',
  updatedAt: '2026-12-13T00:00:00Z',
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

const clipVersion = {
  ...versionOne,
  artifactId: 'clip',
  version: 1,
  fileName: 'clip.mp4',
  runId: 'run_clip',
  stepId: 'render',
  mediaType: 'video/mp4',
  byteLength: 4096,
};

const versionTwoLink =
  '/api/artifacts/outline/versions/2/content?projectId=project_1';
const versionOneLink =
  '/api/artifacts/outline/versions/1/content?projectId=project_1';

const versionTwoDetail = {
  ...versionTwo,
  parents: [{ artifactId: 'outline', version: 1, role: 'primary' }],
  children: [{ artifactId: 'final', version: 1, role: 'source' }],
  contentLink: versionTwoLink,
  diffLink: '/api/artifacts/outline/versions/2/diff?projectId=project_1',
};

const clipDetail = {
  ...clipVersion,
  parents: [],
  children: [],
  contentLink: '/api/artifacts/clip/versions/1/content?projectId=project_1',
  diffLink: null,
};

const artifactsUrl = '/api/projects/project_1/artifacts?limit=200&offset=0';

function page(families: unknown[]) {
  return {
    families,
    offset: 0,
    limit: 200,
    total: families.length,
    hasMore: false,
  };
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
      if (resolved instanceof Promise) {
        return resolved;
      }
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
    if (url === '/api/projects?includeArchived=true&limit=200') {
      return Promise.resolve(reply([project]));
    }
    if (url.includes('/ratings?projectId=')) {
      return Promise.resolve(
        reply({ ratings: [], count: 0, average: null }),
      );
    }
    if (url === '/api/projects/project_1/revisions') {
      return Promise.resolve(reply({ revisions: [], count: 0 }));
    }
    return Promise.resolve(reply({ error: 'not found' }, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

function renderPage(entry = '/artifacts?project=project_1') {
  render(
    <MemoryRouter initialEntries={[entry]}>
      <Routes>
        <Route path="/artifacts" element={<ArtifactsPage />} />
      </Routes>
    </MemoryRouter>,
  );
}

afterEach(() => vi.unstubAllGlobals());

describe('ArtifactsPage', () => {
  it('searches, inspects provenance and compares versions from the list', async () => {
    const fetchMock = stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionOne, versionTwo],
        },
        {
          artifactId: 'clip',
          artifactType: 'step-output',
          versions: [clipVersion],
        },
      ]),
      '/api/artifacts/outline/versions/2?projectId=project_1': versionTwoDetail,
      [versionTwoLink]: () =>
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

    renderPage();

    expect(await screen.findByText('outline')).toBeInTheDocument();
    expect(screen.getByText('clip.mp4')).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('Search artifacts'), {
      target: { value: 'video' },
    });
    await waitFor(() =>
      expect(
        screen.queryByRole('button', { name: 'Version 2' }),
      ).not.toBeInTheDocument(),
    );
    expect(screen.getByText('clip.mp4')).toBeInTheDocument();

    fireEvent.change(screen.getByLabelText('Search artifacts'), {
      target: { value: '' },
    });
    fireEvent.click(await screen.findByRole('button', { name: 'Version 2' }));

    expect(
      await screen.findByRole('heading', { name: 'outline@2' }),
    ).toBeInTheDocument();
    expect(
      await screen.findByText(
        (_, element) =>
          element?.tagName === 'PRE' &&
          Boolean(element.textContent?.includes('"title": "B"')),
      ),
    ).toBeInTheDocument();

    const download = screen.getByRole('link', { name: 'Download' });
    expect(download).toHaveAttribute('href', versionTwoLink);
    expect(download).toHaveAttribute('download', 'outline-v2');

    const runLink = screen.getByRole('link', { name: 'run_inside' });
    expect(runLink).toHaveAttribute('href', '/runs/run_inside');
    const stepLink = screen.getByRole('link', { name: 'outline' });
    expect(stepLink).toHaveAttribute(
      'href',
      '/runs/run_inside#step-outline-1',
    );
    expect(
      screen.getByRole('button', { name: 'outline@1 (primary)' }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'final@1 (source)' }),
    ).toBeInTheDocument();

    const detailUrl = '/api/artifacts/outline/versions/2?projectId=project_1';
    fireEvent.change(screen.getByLabelText('Search artifacts'), {
      target: { value: 'outline' },
    });
    expect(
      screen.getByRole('heading', { name: 'outline@2' }),
    ).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(([url]) => String(url) === detailUrl),
    ).toHaveLength(1);

    fireEvent.click(
      screen.getByRole('button', { name: 'Compare version 2' }),
    );
    const diff = await screen.findByRole('list', { name: 'Line diff' });
    expect(diff).toHaveTextContent('"title": "A"');
    expect(diff).toHaveTextContent('"title": "B"');
    expect(
      fetchMock.mock.calls.filter(([url]) => String(url) === detailUrl),
    ).toHaveLength(1);
    expect(
      fetchMock.mock.calls.filter(([url]) => String(url) === versionTwoLink),
    ).toHaveLength(1);
  });

  it('does not fetch large text for preview and offers download', async () => {
    const largeVersion = {
      ...versionOne,
      artifactId: 'notes',
      version: 1,
      mediaType: 'text/plain',
      byteLength: 300_000,
      fileName: 'notes.txt',
    };
    const largeLink =
      '/api/artifacts/notes/versions/1/content?projectId=project_1';
    const fetchMock = stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'notes',
          artifactType: 'step-output',
          versions: [largeVersion],
        },
      ]),
      '/api/artifacts/notes/versions/1?projectId=project_1': {
        ...largeVersion,
        parents: [],
        children: [],
        contentLink: largeLink,
        diffLink: null,
      },
    });

    renderPage(
      '/artifacts?project=project_1&artifact=notes&version=1',
    );

    expect(
      await screen.findByText(/too large to preview here/i),
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Download' })).toHaveAttribute(
      'href',
      largeLink,
    );
    expect(
      fetchMock.mock.calls.some(([url]) => String(url) === largeLink),
    ).toBe(false);
  });

  it('shows an unsupported media message and keeps download available', async () => {
    const binaryVersion = {
      ...versionOne,
      artifactId: 'bundle',
      version: 1,
      mediaType: 'application/zip',
      byteLength: 2048,
      fileName: 'bundle.zip',
    };
    const binaryLink =
      '/api/artifacts/bundle/versions/1/content?projectId=project_1';
    stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'bundle',
          artifactType: 'step-output',
          versions: [binaryVersion],
        },
      ]),
      '/api/artifacts/bundle/versions/1?projectId=project_1': {
        ...binaryVersion,
        parents: [],
        children: [],
        contentLink: binaryLink,
        diffLink: null,
      },
    });

    renderPage(
      '/artifacts?project=project_1&artifact=bundle&version=1',
    );

    expect(
      await screen.findByText(/cannot be previewed here/i),
    ).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Download' })).toHaveAttribute(
      'href',
      binaryLink,
    );
  });

  it('plays video through the content endpoint and hides absolute paths', async () => {
    const unsafeFileName = 'C:\\Users\\me\\clip.mp4';
    const videoVersion = { ...clipVersion, fileName: unsafeFileName };
    const videoLink =
      '/api/artifacts/clip/versions/1/content?projectId=project_1';
    const fetchMock = stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'clip',
          artifactType: 'step-output',
          versions: [videoVersion],
        },
      ]),
      '/api/artifacts/clip/versions/1?projectId=project_1': {
        ...clipDetail,
        fileName: unsafeFileName,
      },
    });

    renderPage('/artifacts?project=project_1&artifact=clip&version=1');

    const video = await waitFor(() => {
      const element = document.querySelector('video');
      expect(element).not.toBeNull();
      return element as HTMLVideoElement;
    });
    expect(video.controls).toBe(true);
    expect(video).toHaveAttribute('src', videoLink);
    expect(document.body.textContent).not.toMatch(/C:\\Users|\/home\//);
    const download = screen.getByRole('link', { name: 'Download' });
    expect(download).toHaveAttribute('download', 'clip.mp4');
    expect(
      fetchMock.mock.calls.some(([url]) => String(url) === videoLink),
    ).toBe(false);
  });

  it('cancels an in-flight comparison when the baseline changes to binary', async () => {
    const versionThree = {
      ...versionOne,
      version: 3,
      mediaType: 'video/mp4',
      byteLength: 4096,
    };
    let resolveBaseline: ((response: Response) => void) | null = null;
    const baselinePromise = new Promise<Response>((resolve) => {
      resolveBaseline = resolve;
    });
    const fetchMock = stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionOne, versionTwo, versionThree],
        },
      ]),
      '/api/artifacts/outline/versions/2?projectId=project_1': versionTwoDetail,
      [versionTwoLink]: () =>
        new Response('{"title":"B"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      [versionOneLink]: () => baselinePromise,
    });

    renderPage(
      '/artifacts?project=project_1&artifact=outline&version=2&compare=1',
    );

    expect(
      await screen.findByText('Comparing versions…'),
    ).toBeInTheDocument();
    fireEvent.change(screen.getByLabelText('Compare with'), {
      target: { value: 'outline@3' },
    });

    expect(
      await screen.findByText(/Line diff is available for text and JSON/),
    ).toBeInTheDocument();
    expect(screen.queryByText('Comparing versions…')).not.toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Compare versions' }),
    ).toBeEnabled();

    await act(async () => {
      resolveBaseline?.(
        new Response('{"title":"A"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      );
    });
    expect(
      screen.queryByRole('list', { name: 'Line diff' }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByText(/Line diff is available for text and JSON/),
    ).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(([url]) => String(url) === versionTwoLink),
    ).toHaveLength(1);
  });

  it('does not link revision versions to a run', async () => {
    const revisionVersion = {
      ...versionOne,
      artifactId: 'revised',
      version: 1,
      artifactType: 'revision',
      fileName: 'revised.zip',
      runId: 'revision_1',
      stepId: '',
      attempt: 0,
      mediaType: 'application/zip',
    };
    const revisionLink =
      '/api/artifacts/revised/versions/1/content?projectId=project_1';
    stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'revised',
          artifactType: 'revision',
          versions: [revisionVersion],
        },
      ]),
      '/api/artifacts/revised/versions/1?projectId=project_1': {
        ...revisionVersion,
        parents: [],
        children: [],
        contentLink: revisionLink,
        diffLink: null,
      },
    });

    renderPage('/artifacts?project=project_1&artifact=revised&version=1');

    expect(
      await screen.findByRole('heading', { name: 'revised@1' }),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('link', { name: 'revision_1' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('link', { name: /Run revision_1/ }),
    ).not.toBeInTheDocument();
    expect(
      screen.getByText(/Revision version; no run recorded/),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('link', { name: 'Download' }),
    ).toHaveAttribute('href', revisionLink);
  });

  it('reports a missing previous version instead of a failed comparison', async () => {
    stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionTwo],
        },
      ]),
      '/api/artifacts/outline/versions/2?projectId=project_1': versionTwoDetail,
      [versionTwoLink]: () =>
        new Response('{"title":"B"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      [versionOneLink]: new Response(JSON.stringify({ error: 'not found' }), {
        status: 404,
        headers: { 'Content-Type': 'application/json' },
      }),
    });

    renderPage(
      '/artifacts?project=project_1&artifact=outline&version=2&compare=1',
    );

    expect(
      await screen.findByText(
        /previous version \(version 1\) is missing/i,
      ),
    ).toBeInTheDocument();
  });

  it('approves an artifact version from the browser and shows the actor', async () => {
    const decision = {
      artifactId: 'outline',
      version: 1,
      decision: 'approved',
      comment: 'Looks ready.',
      actor: 'owner',
      decidedAt: '2026-12-14T00:00:00Z',
    };
    const base = stubFetch({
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
        contentLink: versionOneLink,
        diffLink: null,
      },
      [versionOneLink]: () =>
        new Response('{"title":"A"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
    });
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      if (
        String(input) ===
          '/api/artifacts/outline/versions/1/decision?projectId=project_1' &&
        init?.method === 'POST'
      ) {
        return Promise.resolve(reply(decision));
      }
      return base(input);
    });
    vi.stubGlobal('fetch', fetchMock);

    renderPage('/artifacts?project=project_1&artifact=outline&version=1');

    expect(
      await screen.findByRole('heading', { name: 'outline@1' }),
    ).toBeInTheDocument();
    expect(
      await screen.findByText(/Review, ratings and revisions/),
    ).toBeInTheDocument();
    fireEvent.click(screen.getByLabelText('Approve'));
    fireEvent.change(screen.getByLabelText('Decision note (optional)'), {
      target: { value: 'Looks ready.' },
    });
    fireEvent.click(screen.getByRole('button', { name: 'Record decision' }));
    fireEvent.click(screen.getByRole('button', { name: 'Approve artifact' }));

    expect(
      await screen.findByText('Artifact version approved.'),
    ).toBeInTheDocument();
    expect((await screen.findAllByText('Approved')).length).toBeGreaterThan(0);
    expect(screen.getAllByText('owner').length).toBeGreaterThan(0);
    expect(screen.getAllByText(/Looks ready\./).length).toBeGreaterThan(0);
    expect(
      fetchMock.mock.calls.some(
        ([url, init]) =>
          String(url) ===
            '/api/artifacts/outline/versions/1/decision?projectId=project_1' &&
          init?.method === 'POST',
      ),
    ).toBe(true);
  });

  it('focuses and scrolls the selected version detail and keeps it in view on another selection', async () => {
    const versionOneDetail = {
      ...versionOne,
      parents: [],
      children: [],
      contentLink: versionOneLink,
      diffLink: null,
    };
    stubFetch({
      [artifactsUrl]: page([
        {
          artifactId: 'outline',
          artifactType: 'step-output',
          versions: [versionOne, versionTwo],
        },
      ]),
      '/api/artifacts/outline/versions/1?projectId=project_1': versionOneDetail,
      '/api/artifacts/outline/versions/2?projectId=project_1': versionTwoDetail,
      [versionOneLink]: () =>
        new Response('{"title":"A"}', {
          status: 200,
          headers: { 'Content-Type': 'application/json' },
        }),
      [versionTwoLink]: () =>
        new Response('{"title":"B"}', {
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

      expect(await screen.findByText('outline')).toBeInTheDocument();
      expect(document.activeElement).toBe(document.body);
      expect(scrollIntoView).not.toHaveBeenCalled();

      fireEvent.click(screen.getByRole('button', { name: 'Version 1' }));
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
        await screen.findByRole('heading', { name: 'outline@1' }),
      ).toBeInTheDocument();

      scrollIntoView.mockClear();
      fireEvent.click(screen.getByRole('button', { name: 'Version 2' }));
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
        await screen.findByRole('heading', { name: 'outline@2' }),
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
});
