import { afterEach, describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { CatalogPage } from './CatalogPage';

const summary = {
  id: 'short-drama-episode',
  name: 'Short-drama episode',
  version: '1.0.0',
  description: 'Draft and review one episode.',
  category: 'video',
  subcategory: 'episode',
  path: 'short-drama-episode',
  metadata: { domain: 'short-drama' },
  scope: 'installation' as const,
};

const detail = {
  ...summary,
  schema: 'storyforge.workflow/v2',
  runtimeContract: 'storyforge.workflow-runtime/v1',
  requiredCapabilities: ['text-generation@1.0.0'],
  inputs: [
    {
      name: 'brief',
      model: 'models/episode-brief.yaml',
      required: true,
      description: 'The episode brief.',
    },
  ],
  outputs: [
    {
      name: 'draft',
      model: 'models/episode-draft.yaml',
      from: 'draft.text',
    },
  ],
  models: [],
  steps: [
    {
      id: 'draft',
      type: 'text.generate',
      version: '1.0.0',
      description: 'Write the draft.',
      metadata: {},
      configuration: {},
      inputs: [],
      outputs: [],
      dependsOn: [],
    },
  ],
};

afterEach(() => vi.unstubAllGlobals());

describe('CatalogPage', () => {
  it('shows a validation error without a retry button when an input is missing', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detail));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
            },
          ]),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/']}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    await userEvent.selectOptions(
      await screen.findByLabelText(/^project$/i),
      'project_1',
    );
    await screen.findByText(/models\/episode-draft\.yaml · from draft\.text/);
    await userEvent.click(screen.getByRole('button', { name: /start run/i }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Input "brief" is required.',
    );
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
  });

  it('hides Start run when the session cannot execute workflows', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detail));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(reply([]));
      }
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            mode: 'Network',
            actor: 'viewer',
            scopes: ['read', 'run', 'admin'],
            permissions: ['project.read', 'workflow.read', 'artifact.read'],
            kind: 'user',
          }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/']}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    expect(
      await screen.findByText(
        'Starting a run needs the workflow.execute permission.',
      ),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: /start run/i }),
    ).not.toBeInTheDocument();
  });

  it('focuses and scrolls the opened package detail without moving on initial load', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detail));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);
    vi.stubGlobal(
      'matchMedia',
      vi.fn(() => ({ matches: true })),
    );
    const scrollIntoView = vi.fn();
    const original = Element.prototype.scrollIntoView;
    Element.prototype.scrollIntoView = scrollIntoView;
    try {
      render(
        <MemoryRouter initialEntries={['/']}>
          <Routes>
            <Route path="/" element={<CatalogPage />} />
          </Routes>
        </MemoryRouter>,
      );

      const packageButton = await screen.findByRole('button', {
        name: /short-drama episode/i,
      });
      const cardTags = packageButton.querySelector('.package-tags');
      expect(cardTags).toHaveTextContent('video');
      expect(cardTags).toHaveTextContent('episode');
      expect(cardTags).not.toHaveTextContent('short-drama');
      expect(document.activeElement).toBe(document.body);
      expect(scrollIntoView).not.toHaveBeenCalled();

      await userEvent.click(packageButton);
      const heading = await screen.findByRole('heading', {
        name: 'Short-drama episode',
      });
      await waitFor(() => expect(document.activeElement).toBe(heading));
      expect(heading).toHaveAttribute('tabindex', '-1');
      const detailPanel = heading.closest('.package-detail');
      const detailTags = detailPanel?.querySelector('.package-tags');
      expect(detailTags).toHaveTextContent('video');
      expect(detailTags).toHaveTextContent('episode');
      expect(scrollIntoView).toHaveBeenCalledWith({
        block: 'start',
        behavior: 'auto',
      });

      await userEvent.tab();
      expect(document.activeElement).not.toBe(heading);
      expect(heading.closest('.package-detail')).toContainElement(
        document.activeElement as HTMLElement,
      );
    } finally {
      if (original) {
        Element.prototype.scrollIntoView = original;
      } else {
        Reflect.deleteProperty(Element.prototype, 'scrollIntoView');
      }
    }
  });

  it('shows the legacy domain tag only when classification fields are absent', async () => {
    const legacySummary = {
      ...summary,
      category: null,
      subcategory: null,
    };
    const legacyDetail = {
      ...detail,
      category: null,
      subcategory: null,
    };
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(
          reply({ packages: [legacySummary], diagnostics: [] }),
        );
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(legacyDetail));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/']}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
        </Routes>
      </MemoryRouter>,
    );

    const packageButton = await screen.findByRole('button', {
      name: /short-drama episode/i,
    });
    expect(packageButton.querySelector('.package-tags')).toHaveTextContent(
      'short-drama',
    );
    await userEvent.click(packageButton);
    const heading = await screen.findByRole('heading', {
      name: 'Short-drama episode',
    });
    const detailPanel = heading.closest('.package-detail');
    expect(detailPanel?.querySelector('.package-tags')).toBeNull();
  });

  it('uses the latest inputs when retrying a failed run start', async () => {
    let failStart = true;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detail));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
            },
          ]),
        );
      }
      if (url === '/api/runs' && init?.method === 'POST') {
        if (failStart) {
          failStart = false;
          return Promise.resolve(
            reply({ error: 'Start failed.' }, 500, { 'X-Request-Id': 'req_start' }),
          );
        }
        return Promise.resolve(reply({ runId: 'run_9', status: 'queued' }, 202));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/']}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
          <Route path="/runs/:runId" element={<p>run started</p>} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    await userEvent.selectOptions(
      await screen.findByLabelText(/^project$/i),
      'project_1',
    );
    const brief = await screen.findByLabelText(/brief/i);
    fireEvent.change(brief, { target: { value: '{"title":"First"}' } });
    await userEvent.click(screen.getByRole('button', { name: /start run/i }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Start failed.');
    expect(alert).toHaveTextContent('req_start');

    fireEvent.change(brief, { target: { value: '{"title":"Second"}' } });
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));

    await waitFor(() =>
      expect(
        fetchMock.mock.calls.filter(
          ([url, init]) => String(url) === '/api/runs' && init?.method === 'POST',
        ),
      ).toHaveLength(2),
    );
    expect(fetchMock).toHaveBeenLastCalledWith(
      '/api/runs',
      expect.objectContaining({
        body: expect.stringContaining('"title":"Second"'),
      }),
    );
    expect(await screen.findByText('run started')).toBeInTheDocument();
  });

  it('opens a package and starts a run with typed inputs', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detail));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
            },
          ]),
        );
      }
      if (url === '/api/runs') {
        return Promise.resolve(reply({ runId: 'run_9', status: 'queued' }, 202));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/']}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
          <Route path="/runs/:runId" element={<p>run started</p>} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    await userEvent.selectOptions(
      await screen.findByLabelText(/^project$/i),
      'project_1',
    );
    expect(
      await screen.findByText(/models\/episode-draft\.yaml · from draft\.text/),
    ).toBeInTheDocument();
    const brief = await screen.findByLabelText(/brief/i);
    fireEvent.change(brief, { target: { value: '{"title":"The Quiet Part"}' } });
    await userEvent.click(screen.getByRole('button', { name: /start run/i }));

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/runs',
        expect.objectContaining({
          method: 'POST',
          body: expect.stringContaining('"workflowId":"short-drama-episode"'),
        }),
      ),
    );
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/runs',
      expect.objectContaining({
        body: expect.stringContaining('"projectId":"project_1"'),
      }),
    );
    expect(await screen.findByText('run started')).toBeInTheDocument();
  });

  it('fills an object input from an uploaded JSON file', async () => {
    const id = 'a'.repeat(64);
    const detailWithModel = {
      ...detail,
      models: [
        {
          id: 'episode-brief',
          name: 'Episode brief',
          version: '1.0.0',
          kind: 'object',
          description: 'The episode brief.',
          path: 'models/episode-brief.yaml',
          fields: [],
        },
      ],
    };
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detailWithModel));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
            },
          ]),
        );
      }
      if (url === `/api/projects/project_1/uploads/${id}`) {
        return Promise.resolve(
          new Response('{"title":"From upload"}', {
            status: 200,
            headers: { 'Content-Type': 'text/plain' },
          }),
        );
      }
      if (url === '/api/runs' && init?.method === 'POST') {
        return Promise.resolve(reply({ runId: 'run_9', status: 'queued' }, 202));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={[`/?project=project_1&upload=${id}`]}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
          <Route path="/runs/:runId" element={<p>run started</p>} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    expect(
      await screen.findByText(/Uploaded project file available/),
    ).toBeInTheDocument();
    await userEvent.click(
      await screen.findByRole('button', { name: 'Use uploaded file for brief' }),
    );
    const brief = (await screen.findByRole('textbox', {
      name: /brief/i,
    })) as HTMLTextAreaElement;
    await waitFor(() => expect(brief.value).toContain('"title": "From upload"'));
    await userEvent.click(screen.getByRole('button', { name: /start run/i }));

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/runs',
        expect.objectContaining({
          body: expect.stringContaining('"title":"From upload"'),
        }),
      ),
    );
  });

  it('shows a JSON error when a markdown brief fills an object input', async () => {
    const id = 'c'.repeat(64);
    const detailWithModel = {
      ...detail,
      models: [
        {
          id: 'episode-brief',
          name: 'Episode brief',
          version: '1.0.0',
          kind: 'object',
          description: 'The episode brief.',
          path: 'models/episode-brief.yaml',
          fields: [],
        },
      ],
    };
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detailWithModel));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
            },
          ]),
        );
      }
      if (url === `/api/projects/project_1/uploads/${id}`) {
        return Promise.resolve(
          new Response('# Brief\n', {
            status: 200,
            headers: { 'Content-Type': 'text/markdown' },
          }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={[`/?project=project_1&upload=${id}`]}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    await userEvent.click(
      await screen.findByRole('button', { name: 'Use uploaded file for brief' }),
    );
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('not valid JSON');
    expect(alert).toHaveTextContent('Add a JSON file');
    const brief = (await screen.findByRole('textbox', {
      name: /brief/i,
    })) as HTMLTextAreaElement;
    expect(brief.value).toBe('');
  });

  it('resolves a handoff project outside the first project page', async () => {
    const id = 'd'.repeat(64);
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(reply([]));
      }
      if (url === '/api/projects/project_far') {
        return Promise.resolve(
          reply({
            projectId: 'project_far',
            name: 'Far project',
            description: null,
            status: 'active',
            settings: null,
            createdAt: '2026-12-13T00:00:00Z',
            updatedAt: '2026-12-13T00:00:00Z',
          }),
        );
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detail));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={[`/?project=project_far&upload=${id}`]}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    expect(await screen.findByDisplayValue('Far project')).toBeInTheDocument();
    expect(
      await screen.findByText(/Uploaded project file available/),
    ).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/projects/project_far',
      expect.anything(),
    );
  });

  it('fills a text input from an uploaded markdown file', async () => {
    const id = 'b'.repeat(64);
    const detailWithTextModel = {
      ...detail,
      models: [
        {
          id: 'brief',
          name: 'Brief text',
          version: '1.0.0',
          kind: 'text',
          description: 'The brief text.',
          path: 'models/episode-brief.yaml',
          fields: [],
        },
      ],
    };
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detailWithTextModel));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
            },
          ]),
        );
      }
      if (url === `/api/projects/project_1/uploads/${id}`) {
        return Promise.resolve(
          new Response('# Brief\n', {
            status: 200,
            headers: { 'Content-Type': 'text/markdown' },
          }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={[`/?project=project_1&upload=${id}`]}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    await userEvent.click(
      await screen.findByRole('button', { name: 'Use uploaded file for brief' }),
    );
    const brief = (await screen.findByRole('textbox', {
      name: /brief/i,
    })) as HTMLTextAreaElement;
    await waitFor(() => expect(brief.value).toBe('# Brief\n'));
  });

  it('fills a binary input from an uploaded file without downloading its bytes', async () => {
    const id = 'e'.repeat(64);
    const detailWithBinaryModel = {
      ...detail,
      models: [
        {
          id: 'reference',
          name: 'Reference image',
          version: '1.0.0',
          kind: 'binary',
          description: 'An image reference.',
          path: 'models/episode-brief.yaml',
          fields: [],
        },
      ],
    };
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detailWithBinaryModel));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
            },
          ]),
        );
      }
      if (url === '/api/runs' && init?.method === 'POST') {
        return Promise.resolve(reply({ runId: 'run_9', status: 'queued' }, 202));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={[`/?project=project_1&upload=${id}`]}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
          <Route path="/runs/:runId" element={<p>run started</p>} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    await userEvent.click(
      await screen.findByRole('button', { name: 'Use uploaded file for brief' }),
    );
    const brief = (await screen.findByRole('textbox', {
      name: /brief/i,
    })) as HTMLTextAreaElement;
    await waitFor(() => expect(brief.value).toContain(id));
    expect(JSON.parse(brief.value)).toEqual({ uploadArtifactId: id });
    expect(
      fetchMock.mock.calls.some(
        ([url]) => String(url) === `/api/projects/project_1/uploads/${id}`,
      ),
    ).toBe(false);

    await userEvent.click(screen.getByRole('button', { name: /start run/i }));
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/runs',
        expect.objectContaining({
          body: expect.stringContaining(`"uploadArtifactId":"${id}"`),
        }),
      ),
    );
    expect(await screen.findByText('run started')).toBeInTheDocument();
  });

  it('renders model fields and starts a run with typed form values', async () => {
    const id = 'f'.repeat(64);
    const detailWithFields = {
      ...detail,
      models: [
        {
          id: 'episode-brief',
          name: 'Episode brief',
          version: '1.0.0',
          kind: 'object',
          description: 'The episode brief.',
          path: 'models/episode-brief.yaml',
          fields: [
            {
              name: 'title',
              type: 'string',
              required: true,
              description: 'Episode title.',
              constraints: { 'max-length': '200' },
            },
            {
              name: 'premise',
              type: 'string',
              required: true,
              description: 'The story seed.',
              constraints: {},
            },
            {
              name: 'lengthMinutes',
              type: 'integer',
              required: false,
              description: 'Length in minutes.',
              constraints: { minimum: '1', maximum: '1440' },
            },
          ],
        },
      ],
    };
    const start = {
      body: null as { inputs?: unknown } | null,
      headers: null as Record<string, string> | null,
    };
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detailWithFields));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
            },
          ]),
        );
      }
      if (url === '/api/runs' && init?.method === 'POST') {
        start.body = JSON.parse(String(init.body)) as { inputs?: unknown };
        start.headers = init.headers as Record<string, string>;
        return Promise.resolve(reply({ runId: 'run_1', status: 'queued' }, 202));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={[`/?project=project_1&upload=${id}`]}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
          <Route path="/runs/:runId" element={<p>run started</p>} />
        </Routes>
      </MemoryRouter>,
    );

    expect(screen.getByRole('link', { name: 'Recent runs' })).toHaveAttribute(
      'href',
      '/runs',
    );
    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    expect(screen.getByRole('link', { name: 'Recent runs' })).toHaveAttribute(
      'href',
      '/runs?workflow=short-drama-episode%401.0.0',
    );
    expect(await screen.findByText(/Fields:.*title/)).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Edit as JSON' }),
    ).toBeInTheDocument();
    await userEvent.type(
      await screen.findByLabelText(/title/i),
      'The Quiet Part',
    );
    await userEvent.type(
      await screen.findByLabelText(/premise/i),
      'A detective returns to a quiet town.',
    );
    await userEvent.type(
      await screen.findByLabelText(/lengthMinutes/i),
      '12',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Edit as JSON' }));
    const json = (await screen.findByLabelText(/brief JSON value/i)) as HTMLTextAreaElement;
    expect(json.value).toContain('"title": "The Quiet Part"');
    await userEvent.click(screen.getByRole('button', { name: 'Use model form' }));
    expect(
      (await screen.findByLabelText(/title/i) as HTMLTextAreaElement).value,
    ).toBe('The Quiet Part');
    await userEvent.click(screen.getByRole('button', { name: /start run/i }));

    await waitFor(() => expect(start.body).not.toBeNull());
    expect(start.body?.inputs).toEqual({
      brief: {
        title: 'The Quiet Part',
        premise: 'A detective returns to a quiet town.',
        lengthMinutes: 12,
      },
    });
    expect(start.headers?.['Idempotency-Key']).toBeTruthy();
    expect(await screen.findByText('run started')).toBeInTheDocument();
  });

  it('maps an uploaded markdown brief into object form fields', async () => {
    const id = '1'.repeat(64);
    const detailWithFields = {
      ...detail,
      models: [
        {
          id: 'episode-brief',
          name: 'Episode brief',
          version: '1.0.0',
          kind: 'object',
          description: 'The episode brief.',
          path: 'models/episode-brief.yaml',
          fields: [
            {
              name: 'title',
              type: 'string',
              required: true,
              description: 'Episode title.',
              constraints: {},
            },
            {
              name: 'premise',
              type: 'string',
              required: true,
              description: 'The story seed.',
              constraints: {},
            },
            {
              name: 'lengthMinutes',
              type: 'integer',
              required: false,
              description: 'Requested length.',
              constraints: { minimum: '1', maximum: '60' },
            },
          ],
        },
      ],
    };
    const start = { body: null as { inputs?: unknown } | null };
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detailWithFields));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
            },
          ]),
        );
      }
      if (url === `/api/projects/project_1/uploads/${id}`) {
        return Promise.resolve(
          new Response(
            '# The Quiet Part\n\n## Premise\nA detective returns to a quiet town.\n\n## Length minutes\n12\n',
            {
              status: 200,
              headers: { 'Content-Type': 'text/markdown' },
            },
          ),
        );
      }
      if (url === '/api/runs' && init?.method === 'POST') {
        start.body = JSON.parse(String(init.body)) as { inputs?: unknown };
        return Promise.resolve(reply({ runId: 'run_1', status: 'queued' }, 202));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={[`/?project=project_1&upload=${id}`]}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
          <Route path="/runs/:runId" element={<p>run started</p>} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    await userEvent.click(
      await screen.findByRole('button', { name: 'Use uploaded file for brief' }),
    );
    expect(await screen.findByRole('status')).toHaveTextContent(/uploaded brief/);
    const title = (await screen.findByLabelText(/title/i)) as HTMLTextAreaElement;
    const premise = (await screen.findByLabelText(/premise/i)) as HTMLTextAreaElement;
    const length = (await screen.findByLabelText(/lengthMinutes/i)) as HTMLInputElement;
    expect(title.value).toBe('The Quiet Part');
    expect(premise.value).toBe('A detective returns to a quiet town.');
    expect(length.value).toBe('12');

    await userEvent.click(screen.getByRole('button', { name: /start run/i }));
    await waitFor(() => expect(start.body).not.toBeNull());
    expect(start.body?.inputs).toEqual({
      brief: {
        title: 'The Quiet Part',
        premise: 'A detective returns to a quiet town.',
        lengthMinutes: 12,
      },
    });
    expect(await screen.findByText('run started')).toBeInTheDocument();
  });

  it('keeps wrong-typed JSON values in the JSON editor', async () => {
    const id = '3'.repeat(64);
    const detailWithFields = {
      ...detail,
      models: [
        {
          id: 'episode-brief',
          name: 'Episode brief',
          version: '1.0.0',
          kind: 'object',
          description: 'The episode brief.',
          path: 'models/episode-brief.yaml',
          fields: [
            {
              name: 'title',
              type: 'string',
              required: true,
              description: 'Episode title.',
              constraints: {},
            },
            {
              name: 'premise',
              type: 'string',
              required: true,
              description: 'The story seed.',
              constraints: {},
            },
          ],
        },
      ],
    };
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detailWithFields));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
            },
          ]),
        );
      }
      if (url === `/api/projects/project_1/uploads/${id}`) {
        return Promise.resolve(
          new Response('{"title":123,"premise":"A premise"}', {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
          }),
        );
      }
      if (url === '/api/runs' && init?.method === 'POST') {
        return Promise.resolve(reply({ runId: 'run_9', status: 'queued' }, 202));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={[`/?project=project_1&upload=${id}`]}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    await userEvent.click(
      await screen.findByRole('button', { name: 'Use uploaded file for brief' }),
    );
    const json = (await screen.findByLabelText(/brief JSON value/i)) as HTMLTextAreaElement;
    expect(JSON.parse(json.value)).toEqual({
      title: 123,
      premise: 'A premise',
    });
    expect(screen.queryByLabelText(/^title/i)).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: /start run/i }));
    expect(await screen.findByText(/title must be a string/i)).toBeInTheDocument();
  });

  it('warns when a markdown brief leaves required fields blank', async () => {
    const id = '2'.repeat(64);
    const detailWithFields = {
      ...detail,
      models: [
        {
          id: 'episode-brief',
          name: 'Episode brief',
          version: '1.0.0',
          kind: 'object',
          description: 'The episode brief.',
          path: 'models/episode-brief.yaml',
          fields: [
            {
              name: 'title',
              type: 'string',
              required: true,
              description: 'Episode title.',
              constraints: {},
            },
            {
              name: 'premise',
              type: 'string',
              required: true,
              description: 'The story seed.',
              constraints: {},
            },
          ],
        },
      ],
    };
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detailWithFields));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
            },
          ]),
        );
      }
      if (url === `/api/projects/project_1/uploads/${id}`) {
        return Promise.resolve(
          new Response('# The Quiet Part\n', {
            status: 200,
            headers: { 'Content-Type': 'text/markdown' },
          }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={[`/?project=project_1&upload=${id}`]}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    await userEvent.click(
      await screen.findByRole('button', { name: 'Use uploaded file for brief' }),
    );
    expect(await screen.findByRole('status')).toHaveTextContent(
      'Still required: premise.',
    );
    expect(
      (await screen.findByLabelText(/title/i) as HTMLTextAreaElement).value,
    ).toBe('The Quiet Part');
  });

  it('shows field-level errors before start when required form fields are blank', async () => {
    const detailWithFields = {
      ...detail,
      models: [
        {
          id: 'episode-brief',
          name: 'Episode brief',
          version: '1.0.0',
          kind: 'object',
          description: 'The episode brief.',
          path: 'models/episode-brief.yaml',
          fields: [
            {
              name: 'title',
              type: 'string',
              required: true,
              description: 'Episode title.',
              constraints: {},
            },
            {
              name: 'premise',
              type: 'string',
              required: true,
              description: 'The story seed.',
              constraints: {},
            },
          ],
        },
      ],
    };
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detailWithFields));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
            },
          ]),
        );
      }
      if (url === '/api/runs' && init?.method === 'POST') {
        return Promise.resolve(reply({ runId: 'run_1', status: 'queued' }, 202));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/?project=project_1']}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    await userEvent.click(screen.getByRole('button', { name: /start run/i }));

    expect(await screen.findByText('title is required.')).toBeInTheDocument();
    expect(await screen.findByText('premise is required.')).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(
        ([url, init]) => String(url) === '/api/runs' && init?.method === 'POST',
      ),
    ).toBe(false);
  });

  it('shows a host validation error next to the matching field', async () => {
    const detailWithFields = {
      ...detail,
      models: [
        {
          id: 'episode-brief',
          name: 'Episode brief',
          version: '1.0.0',
          kind: 'object',
          description: 'The episode brief.',
          path: 'models/episode-brief.yaml',
          fields: [
            {
              name: 'title',
              type: 'string',
              required: true,
              description: 'Episode title.',
              constraints: {},
            },
            {
              name: 'premise',
              type: 'string',
              required: true,
              description: 'The story seed.',
              constraints: {},
            },
          ],
        },
      ],
    };
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detailWithFields));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
            },
          ]),
        );
      }
      if (url === '/api/runs' && init?.method === 'POST') {
        return Promise.resolve(
          reply(
            {
              error:
                "Workflow input 'brief': 'title' must be at most 5 characters.",
            },
            400,
          ),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/?project=project_1']}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    await userEvent.type(await screen.findByLabelText(/title/i), 'A title');
    await userEvent.type(await screen.findByLabelText(/premise/i), 'A premise');
    await userEvent.click(screen.getByRole('button', { name: /start run/i }));

    expect(
      await screen.findByText('title must be at most 5 characters.'),
    ).toBeInTheDocument();
  });

  it('reuses the idempotency key when retrying an unchanged start', async () => {
    const detailWithFields = {
      ...detail,
      models: [
        {
          id: 'episode-brief',
          name: 'Episode brief',
          version: '1.0.0',
          kind: 'object',
          description: 'The episode brief.',
          path: 'models/episode-brief.yaml',
          fields: [
            {
              name: 'title',
              type: 'string',
              required: true,
              description: 'Episode title.',
              constraints: {},
            },
            {
              name: 'premise',
              type: 'string',
              required: true,
              description: 'The story seed.',
              constraints: {},
            },
          ],
        },
      ],
    };
    let attempts = 0;
    const keys: string[] = [];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(reply(detailWithFields));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-13T00:00:00Z',
              updatedAt: '2026-12-13T00:00:00Z',
            },
          ]),
        );
      }
      if (url === '/api/runs' && init?.method === 'POST') {
        attempts += 1;
        const headers = init.headers as Record<string, string>;
        keys.push(headers['Idempotency-Key']);
        if (attempts === 1) {
          return Promise.resolve(reply({ error: 'Start failed.' }, 500));
        }
        return Promise.resolve(reply({ runId: 'run_1', status: 'queued' }, 202));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/?project=project_1']}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
          <Route path="/runs/:runId" element={<p>run started</p>} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    await userEvent.type(await screen.findByLabelText(/title/i), 'The Quiet Part');
    await userEvent.type(
      await screen.findByLabelText(/premise/i),
      'A detective returns.',
    );
    await userEvent.click(screen.getByRole('button', { name: /start run/i }));
    expect(await screen.findByText('Start failed.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));

    expect(await screen.findByText('run started')).toBeInTheDocument();
    expect(keys).toHaveLength(2);
    expect(keys[0]).toBeTruthy();
    expect(keys[0]).toBe(keys[1]);
  });

  it('labels installation and organization package scopes', async () => {
    const organizationSummary = {
      ...summary,
      id: 'organization-package',
      name: 'Organization package',
      path: 'organization-package-v1.0.0',
      scope: 'organization' as const,
    };
    const organizationDetail = {
      ...detail,
      ...organizationSummary,
    };
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(
          reply({
            packages: [summary, organizationSummary],
            diagnostics: [],
          }),
        );
      }
      if (url === '/api/workflows/organization-package/1.0.0') {
        return Promise.resolve(reply(organizationDetail));
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/']}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
        </Routes>
      </MemoryRouter>,
    );

    const installationCard = await screen.findByRole('button', {
      name: /short-drama episode/i,
    });
    expect(installationCard).toHaveTextContent('Installation');
    const organizationCard = screen.getByRole('button', {
      name: /organization package/i,
    });
    expect(organizationCard).toHaveTextContent('Organization');
    await userEvent.click(organizationCard);
    const heading = await screen.findByRole('heading', {
      name: 'Organization package',
    });
    const detailPanel = heading.closest('.package-detail');
    expect(detailPanel).toHaveTextContent('Organization');
    expect(detailPanel).not.toHaveTextContent('Installation');
  });

  it('shows a 404 package as not found in the active organization', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [summary], diagnostics: [] }));
      }
      if (url === '/api/workflows/short-drama-episode/1.0.0') {
        return Promise.resolve(
          reply(
            { error: "Workflow 'short-drama-episode@1.0.0' was not found." },
            404,
            { 'X-Request-Id': 'req_missing_package' },
          ),
        );
      }
      if (url === '/api/projects?includeArchived=false&limit=200') {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/']}>
        <Routes>
          <Route path="/" element={<CatalogPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: /short-drama episode/i }),
    );
    expect(
      await screen.findByText(
        'This workflow package was not found in the active organization.',
      ),
    ).toBeInTheDocument();
    expect(screen.getByText(/req_missing_package/)).toBeInTheDocument();
  });
});
