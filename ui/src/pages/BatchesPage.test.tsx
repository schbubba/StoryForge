import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router-dom';
import type { BatchDetail, BatchSummary } from '../api/client';
import { reply } from '../test/reply';
import { BatchPage } from './BatchPage';
import { BatchesPage } from './BatchesPage';

const project = {
  projectId: 'project_1',
  name: 'First project',
  description: null,
  status: 'active',
  runCount: 0,
  createdAt: '2026-12-13T00:00:00Z',
  updatedAt: '2026-12-13T00:00:00Z',
};

const batch: BatchSummary = {
  batchId: 'batch_1',
  workflowId: 'short-drama-episode',
  workflowVersion: '1.0.0',
  projectId: 'project_1',
  status: 'running',
  runCount: 2,
  createdAt: '2026-12-13T00:00:00Z',
};

const workflowSummary = {
  id: 'short-drama-episode',
  name: 'Short-drama episode',
  version: '1.0.0',
  description: 'Draft one episode.',
  path: 'short-drama-episode',
  metadata: {},
};

const workflowDetail = {
  ...workflowSummary,
  schema: 'storyforge.workflow/v2',
  runtimeContract: 'storyforge.workflow-runtime/v1',
  requiredCapabilities: ['text-generation@1.0.0'],
  inputs: [
    {
      name: 'brief',
      model: 'models/brief.yaml',
      required: true,
      description: 'The episode brief.',
    },
  ],
  outputs: [],
  models: [
    {
      id: 'brief',
      name: 'Episode brief',
      version: '1.0.0',
      kind: 'object',
      description: 'The episode brief.',
      path: 'models/brief.yaml',
      fields: [
        {
          name: 'title',
          type: 'string',
          required: true,
          description: 'Episode title.',
          constraints: {},
        },
      ],
    },
  ],
  steps: [],
};

const plainWorkflowDetail = {
  ...workflowDetail,
  inputs: [],
  models: [],
};

const createdBatch: BatchDetail = {
  batchId: 'batch_9',
  workflowId: 'short-drama-episode',
  workflowVersion: '1.0.0',
  projectId: 'project_1',
  status: 'succeeded',
  createdAt: '2026-12-16T00:00:00Z',
  runs: [
    { runId: 'run_1', status: 'succeeded' },
    { runId: 'run_2', status: 'succeeded' },
  ],
};

function commonReply(url: string, init?: RequestInit, options?: {
  batches?: BatchSummary[];
  detail?: typeof workflowDetail;
}) {
  const batches = options?.batches ?? [];
  const detail = options?.detail ?? workflowDetail;
  if (url.startsWith('/api/projects?')) {
    return Promise.resolve(reply([project]));
  }
  if (url === '/api/workflows') {
    return Promise.resolve(reply({ packages: [workflowSummary], diagnostics: [] }));
  }
  if (url === '/api/workflows/short-drama-episode/1.0.0') {
    return Promise.resolve(reply(detail));
  }
  if (url === '/api/batches' && init?.method === 'POST') {
    return Promise.resolve(reply(createdBatch, 201));
  }
  if (url === '/api/batches/batch_9') {
    return Promise.resolve(reply(createdBatch));
  }
  if (url === '/api/auth/me') {
    return Promise.resolve(
      reply({ mode: 'Local', actor: 'owner', scopes: ['read', 'run'], kind: 'local' }),
    );
  }
  if (url.startsWith('/api/batches?')) {
    return Promise.resolve(reply(batches));
  }
  return Promise.resolve(reply({ error: 'not found' }, 404));
}

function LocationSearch() {
  const location = useLocation();
  return <p data-testid="location-search">{location.search}</p>;
}

function replyFor(url: string) {
  if (url.startsWith('/api/projects?')) {
    return Promise.resolve(reply([project]));
  }
  if (url.startsWith('/api/batches?')) {
    return Promise.resolve(reply([batch]));
  }
  return Promise.resolve(reply({ error: 'not found' }, 404));
}

afterEach(() => vi.unstubAllGlobals());

describe('BatchesPage', () => {
  it('lists batches with child count and active indicator', async () => {
    vi.stubGlobal('fetch', vi.fn((input: RequestInfo | URL) => replyFor(String(input))));

    render(
      <MemoryRouter initialEntries={['/batches']}>
        <Routes>
          <Route path="/batches" element={<BatchesPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(await screen.findByRole('link', { name: 'batch_1' })).toHaveAttribute(
      'href',
      '/batches/batch_1',
    );
    expect(screen.getByText('1 active batch in this list.')).toBeInTheDocument();
    expect(screen.getByText('Active')).toBeInTheDocument();
    expect(screen.getByText('2')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'project_1' })).toHaveAttribute(
      'href',
      '/projects/project_1',
    );
  });

  it('hides batch start controls when the session cannot execute workflows', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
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
        return commonReply(url, init, { batches: [] });
      }),
    );

    render(
      <MemoryRouter initialEntries={['/batches']}>
        <Routes>
          <Route path="/batches" element={<BatchesPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(await screen.findByText('No batches yet.')).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Start batch' }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Start a batch' }),
    ).not.toBeInTheDocument();
  });

  it('applies project and status filters to the API query', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => replyFor(String(input)));
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/batches']}>
        <Routes>
          <Route path="/batches" element={<BatchesPage />} />
        </Routes>
      </MemoryRouter>,
    );
    await screen.findByRole('link', { name: 'batch_1' });

    await userEvent.selectOptions(screen.getByLabelText('Project'), 'project_1');
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/batches?limit=51&offset=0&projectId=project_1',
        expect.anything(),
      ),
    );

    await userEvent.selectOptions(screen.getByLabelText('Status'), 'failed');
    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        '/api/batches?limit=51&offset=0&projectId=project_1&status=failed',
        expect.anything(),
      ),
    );
  });

  it('keeps the create form open state in the URL and clears it on close', async () => {
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) =>
        commonReply(String(input), init, { batches: [batch] }),
      ),
    );

    render(
      <MemoryRouter initialEntries={['/batches?create=1&status=failed']}>
        <Routes>
          <Route
            path="/batches"
            element={
              <>
                <BatchesPage />
                <LocationSearch />
              </>
            }
          />
        </Routes>
      </MemoryRouter>,
    );

    expect(
      await screen.findByRole('heading', { name: 'Start a batch' }),
    ).toBeInTheDocument();
    expect(screen.getByTestId('location-search')).toHaveTextContent(
      '?create=1&status=failed',
    );

    await userEvent.click(screen.getByRole('button', { name: 'Close' }));
    await waitFor(() =>
      expect(
        screen.queryByRole('heading', { name: 'Start a batch' }),
      ).not.toBeInTheDocument(),
    );
    expect(screen.getByTestId('location-search')).toHaveTextContent(
      '?status=failed',
    );
  });

  it('shows a loading project state instead of no active projects while projects load', async () => {
    let resolveProjects: ((value: Response) => void) | null = null;
    vi.stubGlobal(
      'fetch',
      vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
        const url = String(input);
        if (url.startsWith('/api/projects?')) {
          return new Promise<Response>((resolve) => {
            resolveProjects = resolve;
          });
        }
        return commonReply(url, init);
      }),
    );

    render(
      <MemoryRouter initialEntries={['/batches?create=1']}>
        <Routes>
          <Route path="/batches" element={<BatchesPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(
      await screen.findByRole('heading', { name: 'Start a batch' }),
    ).toBeInTheDocument();
    expect(screen.getByLabelText('Batch project')).toBeDisabled();
    expect(screen.queryByText(/No active projects/)).not.toBeInTheDocument();
    expect(
      screen.getByRole('option', { name: 'Loading projects…' }),
    ).toBeInTheDocument();

    await waitFor(() => expect(resolveProjects).not.toBeNull());
    await act(async () => {
      resolveProjects?.(reply([project]));
    });
    await waitFor(() =>
      expect(screen.getByLabelText('Batch project')).toBeEnabled(),
    );
    expect(
      screen.getByRole('option', { name: 'Select a project' }),
    ).toBeInTheDocument();
  });

  it('opens the create form from the empty state and validates required values', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) =>
      commonReply(String(input), init),
    );
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/batches']}>
        <Routes>
          <Route path="/batches" element={<BatchesPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(await screen.findByText('No batches yet.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Start a batch' }));

    expect(
      await screen.findByRole('heading', { name: 'Start a batch' }),
    ).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Start batch' }));
    expect(
      await screen.findByText('Select a project before you start a batch.'),
    ).toBeInTheDocument();

    await userEvent.selectOptions(
      screen.getByLabelText('Batch project'),
      'project_1',
    );
    await userEvent.click(screen.getByRole('button', { name: 'Start batch' }));
    expect(
      await screen.findByText(
        'Select a workflow and version before you start a batch.',
      ),
    ).toBeInTheDocument();

    await userEvent.selectOptions(
      screen.getByLabelText('Workflow package'),
      'short-drama-episode',
    );
    await userEvent.selectOptions(screen.getByLabelText('Version'), '1.0.0');
    await userEvent.click(screen.getByRole('button', { name: 'Start batch' }));

    expect(
      await screen.findByText(
        'Fix the input errors for item 1 before you start a batch.',
      ),
    ).toBeInTheDocument();
    expect(await screen.findByText('title is required.')).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(
        ([url, init]) => String(url) === '/api/batches' && init?.method === 'POST',
      ),
    ).toBe(false);
  });

  it('creates a batch with multiple items and overrides then opens the batch detail', async () => {
    let requestBody: unknown = null;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/batches' && init?.method === 'POST') {
        requestBody = JSON.parse(String(init.body));
        return Promise.resolve(reply(createdBatch, 201));
      }
      return commonReply(url, init, { batches: [batch] });
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/batches']}>
        <Routes>
          <Route path="/batches" element={<BatchesPage />} />
          <Route path="/batches/:batchId" element={<BatchPage />} />
        </Routes>
      </MemoryRouter>,
    );

    await screen.findByRole('link', { name: 'batch_1' });
    await userEvent.click(screen.getByRole('button', { name: 'Start batch' }));
    await screen.findByRole('heading', { name: 'Start a batch' });

    await userEvent.selectOptions(
      screen.getByLabelText('Batch project'),
      'project_1',
    );
    await userEvent.selectOptions(
      screen.getByLabelText('Workflow package'),
      'short-drama-episode',
    );
    await userEvent.selectOptions(screen.getByLabelText('Version'), '1.0.0');
    await userEvent.type(await screen.findByLabelText(/title/i), 'First item');
    await userEvent.click(screen.getByRole('button', { name: 'Add item' }));
    expect(screen.getByRole('button', { name: 'Item 2' })).toHaveAttribute(
      'aria-pressed',
      'true',
    );
    await userEvent.type(screen.getByLabelText(/title/i), 'Second item');
    await userEvent.type(screen.getByLabelText('Provider override'), 'local');
    await userEvent.type(screen.getByLabelText('Model override'), 'model-a');
    await userEvent.click(screen.getByRole('button', { name: 'Start batch' }));

    await waitFor(() => expect(requestBody).not.toBeNull());
    expect(requestBody).toEqual({
      projectId: 'project_1',
      workflowId: 'short-drama-episode',
      version: '1.0.0',
      items: [
        { inputs: { brief: { title: 'First item' } } },
        { inputs: { brief: { title: 'Second item' } } },
      ],
      provider: 'local',
      model: 'model-a',
    });
    expect(await screen.findByRole('link', { name: 'run_1' })).toHaveAttribute(
      'href',
      '/runs/run_1',
    );
    expect(screen.getByRole('link', { name: 'run_2' })).toHaveAttribute(
      'href',
      '/runs/run_2',
    );
  });

  it('keeps inputs after an API error and retries with the latest override', async () => {
    let attempts = 0;
    const bodies: Array<{ model?: string }> = [];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/batches' && init?.method === 'POST') {
        attempts += 1;
        bodies.push(JSON.parse(String(init.body)) as { model?: string });
        if (attempts === 1) {
          return Promise.resolve(
            reply({ error: 'The host token lacks the run scope.' }, 403, {
              'X-Request-Id': 'req_batch',
            }),
          );
        }
        return Promise.resolve(reply(createdBatch, 201));
      }
      return commonReply(url, init, { detail: plainWorkflowDetail });
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/batches']}>
        <Routes>
          <Route path="/batches" element={<BatchesPage />} />
          <Route path="/batches/:batchId" element={<p>batch detail</p>} />
        </Routes>
      </MemoryRouter>,
    );

    await userEvent.click(
      await screen.findByRole('button', { name: 'Start batch' }),
    );
    await userEvent.selectOptions(
      screen.getByLabelText('Batch project'),
      'project_1',
    );
    await userEvent.selectOptions(
      screen.getByLabelText('Workflow package'),
      'short-drama-episode',
    );
    await userEvent.selectOptions(screen.getByLabelText('Version'), '1.0.0');
    await screen.findByText(/takes no inputs/i);
    await userEvent.type(screen.getByLabelText('Model override'), 'first-model');
    await userEvent.click(screen.getByRole('button', { name: 'Start batch' }));

    expect(
      await screen.findByText('The host token lacks the run scope.'),
    ).toBeInTheDocument();
    expect(screen.getByText('req_batch')).toBeInTheDocument();
    expect(screen.getByLabelText('Batch project')).toHaveValue('project_1');
    expect(screen.getByLabelText('Model override')).toHaveValue('first-model');

    await userEvent.clear(screen.getByLabelText('Model override'));
    await userEvent.type(screen.getByLabelText('Model override'), 'second-model');
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));

    expect(await screen.findByText('batch detail')).toBeInTheDocument();
    expect(bodies.map((body) => body.model)).toEqual([
      'first-model',
      'second-model',
    ]);
  });

  it('blocks duplicate submits while a batch is starting', async () => {
    let resolvePost: ((value: Response) => void) | null = null;
    const postCalls: RequestInit[] = [];
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url === '/api/batches' && init?.method === 'POST') {
        postCalls.push(init);
        return new Promise<Response>((resolve) => {
          resolvePost = resolve;
        });
      }
      return commonReply(url, init, { detail: plainWorkflowDetail });
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/batches?create=1']}>
        <Routes>
          <Route path="/batches" element={<BatchesPage />} />
          <Route path="/batches/:batchId" element={<p>batch detail</p>} />
        </Routes>
      </MemoryRouter>,
    );

    await screen.findByRole('heading', { name: 'Start a batch' });
    await userEvent.selectOptions(
      screen.getByLabelText('Batch project'),
      'project_1',
    );
    await userEvent.selectOptions(
      screen.getByLabelText('Workflow package'),
      'short-drama-episode',
    );
    await userEvent.selectOptions(screen.getByLabelText('Version'), '1.0.0');
    await screen.findByText(/takes no inputs/i);

    const form = screen.getByRole('form', { name: 'Start a batch' });
    fireEvent.submit(form);
    fireEvent.submit(form);
    expect(postCalls).toHaveLength(1);
    expect(
      screen.getByRole('button', { name: 'Starting batch…' }),
    ).toBeDisabled();

    await act(async () => {
      resolvePost?.(reply(createdBatch, 201));
    });
    expect(await screen.findByText('batch detail')).toBeInTheDocument();
    expect(postCalls).toHaveLength(1);
  });
});
