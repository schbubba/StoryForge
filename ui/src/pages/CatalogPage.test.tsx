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
  path: 'short-drama-episode',
  metadata: { domain: 'short-drama' },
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
    await waitFor(() => expect(brief.value).toContain('# Brief'));
    expect(JSON.parse(brief.value)).toBe('# Brief\n');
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
});
