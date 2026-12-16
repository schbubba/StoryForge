import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen } from '@testing-library/react';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { RunPage } from './RunPage';

const run = {
  runId: 'run_1',
  workflowId: 'kit',
  workflowVersion: '1.0.0',
  status: 'succeeded',
  error: null,
  createdAt: '2026-12-12T00:00:00Z',
  updatedAt: '2026-12-12T00:01:00Z',
  projectId: 'project_1',
  steps: [],
  approvals: [],
  pendingStepId: null,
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
    { name: 'missing', model: 'models/later.yaml', from: 'later.asset' },
  ],
  models: [],
  steps: [],
};

const runArtifacts = [
  {
    stepId: 'bundle',
    attempt: 1,
    artifactId: 'sha256:abc123',
    mediaType: 'application/zip',
    path: 'C:\\owner\\private\\bundle.zip',
    byteLength: 2048,
    source: 'result',
    createdAt: '2026-12-12T00:00:30Z',
    outputs: ['kit'],
  },
];

const projectArtifacts = {
  families: [
    {
      artifactId: 'kit:bundle',
      artifactType: 'step-output',
      episodeId: null,
      versions: [
        {
          artifactId: 'kit:bundle',
          version: 3,
          artifactType: 'step-output',
          status: 'draft',
          episodeId: null,
          contentHash: 'sha256:abc123',
          runId: 'run_1',
          stepId: 'bundle',
          attempt: 1,
          mediaType: 'application/zip',
          byteLength: 2048,
          createdAt: '2026-12-12T00:00:30Z',
        },
      ],
    },
  ],
  offset: 0,
  limit: 200,
  total: 1,
  hasMore: false,
};

afterEach(() => vi.unstubAllGlobals());

describe('Run deliverables', () => {
  it('shows declared outputs with produced artifact versions and lineage without paths', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            mode: 'Network',
            actor: 'owner',
            scopes: ['read', 'run', 'approve'],
            kind: 'owner',
          }),
        );
      }
      if (url === '/api/runs/run_1') {
        return Promise.resolve(reply(run));
      }
      if (url === '/api/runs/run_1/steps') {
        return Promise.resolve(reply({ runId: 'run_1', steps: [] }));
      }
      if (url === '/api/runs/run_1/artifacts') {
        return Promise.resolve(reply(runArtifacts));
      }
      if (url === '/api/workflows/kit/1.0.0') {
        return Promise.resolve(reply(workflow));
      }
      if (url === '/api/projects/project_1/artifacts?limit=200&offset=0') {
        return Promise.resolve(reply(projectArtifacts));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/runs/run_1']}>
        <Routes>
          <Route path="/runs/:runId" element={<RunPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(
      await screen.findByRole('heading', { name: 'Deliverables' }),
    ).toBeInTheDocument();
    expect(
      await screen.findByText(/models\/kit\.yaml · from bundle\.bundle/),
    ).toBeInTheDocument();
    const version = screen.getByRole('link', { name: 'Open kit:bundle@3' });
    expect(version).toHaveAttribute(
      'href',
      '/artifacts?project=project_1&artifact=kit%3Abundle&version=3',
    );
    expect(
      screen.getByRole('link', { name: 'Run run_1' }),
    ).toHaveAttribute('href', '/runs/run_1');
    expect(screen.getByText('Not produced yet.')).toBeInTheDocument();
    expect(document.body.textContent).not.toContain('C:\\');
    expect(document.body.textContent).not.toContain('bundle.zip');
  });

  it('explains when the workflow declares no final deliverables', async () => {
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            mode: 'Network',
            actor: 'owner',
            scopes: ['read', 'run'],
            kind: 'owner',
          }),
        );
      }
      if (url === '/api/runs/run_1') {
        return Promise.resolve(reply(run));
      }
      if (url.endsWith('/steps')) {
        return Promise.resolve(reply({ runId: 'run_1', steps: [] }));
      }
      if (url.endsWith('/artifacts')) {
        return Promise.resolve(reply([]));
      }
      if (url === '/api/workflows/kit/1.0.0') {
        return Promise.resolve(reply({ ...workflow, outputs: [] }));
      }
      if (url.startsWith('/api/projects/project_1/artifacts?')) {
        return Promise.resolve(
          reply({ ...projectArtifacts, families: [], total: 0 }),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/runs/run_1']}>
        <Routes>
          <Route path="/runs/:runId" element={<RunPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(
      await screen.findByText('This workflow declares no final deliverables.'),
    ).toBeInTheDocument();
  });

  it('shows declared outputs for legacy runs without a project', async () => {
    const legacyRun = { ...run, projectId: null };
    const fetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            mode: 'Network',
            actor: 'owner',
            scopes: ['read', 'run'],
            kind: 'owner',
          }),
        );
      }
      if (url === '/api/runs/run_1') {
        return Promise.resolve(reply(legacyRun));
      }
      if (url === '/api/runs/run_1/steps') {
        return Promise.resolve(reply({ runId: 'run_1', steps: [] }));
      }
      if (url === '/api/runs/run_1/artifacts') {
        return Promise.resolve(reply(runArtifacts));
      }
      if (url === '/api/workflows/kit/1.0.0') {
        return Promise.resolve(reply(workflow));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', fetchMock);

    render(
      <MemoryRouter initialEntries={['/runs/run_1']}>
        <Routes>
          <Route path="/runs/:runId" element={<RunPage />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(
      await screen.findByRole('heading', { name: 'Deliverables' }),
    ).toBeInTheDocument();
    expect(
      await screen.findByText(/models\/kit\.yaml · from bundle\.bundle/),
    ).toBeInTheDocument();
    const deliverables = screen
      .getByRole('heading', { name: 'Deliverables' })
      .closest('section');
    expect(deliverables).toHaveTextContent('sha256:abc123');
    expect(deliverables).toHaveTextContent('attempt 1');
    expect(
      screen.getAllByRole('link', { name: 'Run run_1' }).length,
    ).toBeGreaterThan(0);
    expect(screen.getByText('Not produced yet.')).toBeInTheDocument();
    expect(
      fetchMock.mock.calls.some(([url]) =>
        String(url).includes('/api/projects/'),
      ),
    ).toBe(false);
    expect(document.body.textContent).not.toContain('C:');
    expect(document.body.textContent).not.toContain('bundle.zip');
  });
});
