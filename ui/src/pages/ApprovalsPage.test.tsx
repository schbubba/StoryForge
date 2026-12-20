import { afterEach, describe, expect, it, vi } from 'vitest';
import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import type {
  ArtifactFamily,
  ArtifactList,
  ArtifactVersionDetail,
  ArtifactVersionSummary,
  ProjectApproval,
  ProjectSummary,
  WorkflowDetail,
  WorkflowRunDetail,
} from '../api/client';
import { reply } from '../test/reply';
import { ApprovalsPage } from './ApprovalsPage';

type WorkflowStep = WorkflowDetail['steps'][number];

const projects: ProjectSummary[] = [
  {
    projectId: 'project_1',
    name: 'First project',
    description: 'Active work.',
    status: 'active',
    runCount: 1,
    createdAt: '2026-12-14T00:00:00Z',
    updatedAt: '2026-12-14T00:00:00Z',
  },
  {
    projectId: 'project_2',
    name: 'Second project',
    description: 'Archived work.',
    status: 'archived',
    runCount: 1,
    createdAt: '2026-12-14T00:00:00Z',
    updatedAt: '2026-12-14T00:00:00Z',
  },
];

const pendingEarly: ProjectApproval = {
  runId: 'run_early',
  stepId: 'review',
  attempt: 1,
  ageSeconds: 7200,
  runLink: '/runs/run_early#step-review',
};

const pendingLate: ProjectApproval = {
  runId: 'run_late',
  stepId: 'final-review',
  attempt: 2,
  ageSeconds: 300,
  runLink: '/runs/run_late#step-final-review',
};

const workflowSteps: WorkflowStep[] = [
  {
    id: 'collect',
    type: 'transform',
    version: '1.0.0',
    description: 'Collect documents.',
    metadata: {},
    configuration: {},
    inputs: [],
    outputs: [{ name: 'result', model: 'models/subject.yaml' }],
    dependsOn: [],
  },
  {
    id: 'sanitize',
    type: 'transform',
    version: '1.0.0',
    description: 'Make the cover.',
    metadata: {},
    configuration: {},
    inputs: [{ name: 'subject', from: 'collect.result' }],
    outputs: [{ name: 'svg', model: 'models/cover.yaml' }],
    dependsOn: ['collect'],
  },
  {
    id: 'readme',
    type: 'transform',
    version: '1.0.0',
    description: 'Write the README.',
    metadata: {},
    configuration: {},
    inputs: [{ name: 'subject', from: 'collect.result' }],
    outputs: [{ name: 'text', model: 'models/readme.yaml' }],
    dependsOn: ['collect'],
  },
  {
    id: 'review',
    type: 'approval',
    version: '1.0.0',
    description: 'Approve the documents.',
    metadata: { internal: 'token-123' },
    configuration: { prompt: 'Approve the revised documents, cover and README before packaging?' },
    inputs: [
      { name: 'subject', from: 'collect.result' },
      { name: 'cover', from: 'sanitize.svg' },
      { name: 'readme', from: 'readme.text' },
    ],
    outputs: [],
    dependsOn: ['collect', 'sanitize', 'readme'],
  },
  {
    id: 'bundle',
    type: 'transform',
    version: '1.0.0',
    description: 'Package the revised files.',
    metadata: {},
    configuration: {},
    inputs: [],
    outputs: [],
    dependsOn: ['review'],
  },
];

const workflow: WorkflowDetail = {
  id: 'freelancer-onboarding-kit',
  name: 'Freelancer onboarding kit',
  version: '1.0.0',
  description: 'Test workflow.',
  schema: 'storyforge.workflow/v2',
  path: 'secret/path/workflow',
  metadata: { internal: 'token-123' },
  runtimeContract: 'storyforge.workflow-runtime/v1',
  requiredCapabilities: [],
  inputSchema: { type: 'object', properties: {}, additionalProperties: false },
  outputSchema: {},
  inputs: [],
  outputs: [],
  models: [],
  steps: workflowSteps,
  scope: 'installation',
};

const waitingEarly: WorkflowRunDetail = {
  runId: 'run_early',
  workflowId: 'freelancer-onboarding-kit',
  workflowVersion: '1.0.0',
  projectId: 'project_1',
  status: 'waiting_for_approval',
  error: null,
  createdAt: '2026-12-14T00:00:00Z',
  updatedAt: '2026-12-14T01:00:00Z',
  steps: [],
  approvals: [],
  pendingStepId: 'review',
  pendingPrompt: 'Approve the revised documents, cover and README before packaging?',
  pendingInputs: ['subject', 'cover', 'readme'],
};

const waitingLate: WorkflowRunDetail = {
  ...waitingEarly,
  runId: 'run_late',
  projectId: 'project_2',
  updatedAt: '2026-12-14T02:00:00Z',
  pendingStepId: 'final-review',
  pendingPrompt: 'Approve the final package?',
  pendingInputs: [],
  workflowId: 'freelancer-onboarding-kit',
};

const runningEarly: WorkflowRunDetail = {
  ...waitingEarly,
  status: 'running',
  pendingStepId: null,
  pendingPrompt: null,
  pendingInputs: [],
};

const cancelledEarly: WorkflowRunDetail = {
  ...waitingEarly,
  status: 'cancelled',
  pendingStepId: null,
  pendingPrompt: null,
  pendingInputs: [],
};

const versionSummary = (
  artifactId: string,
  stepId: string,
  runId: string,
  version: number,
  mediaType: string,
): ArtifactVersionSummary => ({
  artifactId,
  version,
  artifactType: 'step-output',
  status: 'draft',
  contentHash: 'a'.repeat(64),
  runId,
  stepId,
  attempt: 1,
  mediaType,
  byteLength: 24,
  createdAt: '2026-12-14T00:30:00Z',
  fileName: null,
});

const subjectVersion = versionSummary(
  'freelancer-onboarding-kit:collect',
  'collect',
  'run_early',
  1,
  'application/json',
);
const newerOtherRun = versionSummary(
  'freelancer-onboarding-kit:collect',
  'collect',
  'other_run',
  2,
  'application/json',
);
const coverVersion = versionSummary(
  'freelancer-onboarding-kit:sanitize',
  'sanitize',
  'run_early',
  1,
  'image/svg+xml',
);
const readmeVersion = versionSummary(
  'freelancer-onboarding-kit:readme',
  'readme',
  'run_early',
  1,
  'text/markdown',
);

const families: ArtifactFamily[] = [
  {
    artifactId: 'freelancer-onboarding-kit:collect',
    artifactType: 'step-output',
    versions: [subjectVersion, newerOtherRun],
  },
  {
    artifactId: 'freelancer-onboarding-kit:sanitize',
    artifactType: 'step-output',
    versions: [coverVersion],
  },
  {
    artifactId: 'freelancer-onboarding-kit:readme',
    artifactType: 'step-output',
    versions: [readmeVersion],
  },
];

const contentLinks = {
  subject:
    '/api/artifacts/freelancer-onboarding-kit%3Acollect/versions/1/content?projectId=project_1',
  cover:
    '/api/artifacts/freelancer-onboarding-kit%3Asanitize/versions/1/content?projectId=project_1',
  readme:
    '/api/artifacts/freelancer-onboarding-kit%3Areadme/versions/1/content?projectId=project_1',
};

const contentBodies: Record<string, { body: string; mediaType: string }> = {
  [contentLinks.subject]: {
    body: JSON.stringify({ title: 'The Quiet Part', files: ['cover.svg', 'README.md'] }),
    mediaType: 'application/json',
  },
  [contentLinks.cover]: {
    body: '<svg role="img"><text>Cover art</text></svg>',
    mediaType: 'image/svg+xml',
  },
  [contentLinks.readme]: {
    body: '# Revised README\n\nRead this first.',
    mediaType: 'text/markdown',
  },
};

const detailUrl = (artifactId: string, version: number, projectId: string) =>
  `/api/artifacts/${encodeURIComponent(artifactId)}/versions/${version}` +
  `?projectId=${encodeURIComponent(projectId)}`;

const artifactDetails: Record<string, ArtifactVersionDetail> = {
  [detailUrl(subjectVersion.artifactId, 1, 'project_1')]: {
    ...subjectVersion,
    parents: [],
    children: [],
    contentLink: contentLinks.subject,
    diffLink: null,
  },
  [detailUrl(coverVersion.artifactId, 1, 'project_1')]: {
    ...coverVersion,
    parents: [],
    children: [],
    contentLink: contentLinks.cover,
    diffLink: null,
  },
  [detailUrl(readmeVersion.artifactId, 1, 'project_1')]: {
    ...readmeVersion,
    parents: [],
    children: [],
    contentLink: contentLinks.readme,
    diffLink: null,
  },
};

const artifactPage = (items: ArtifactFamily[], offset = 0, hasMore = false): ArtifactList => ({
  families: items,
  offset,
  limit: 200,
  total: items.reduce((sum, family) => sum + family.versions.length, 0),
  hasMore,
});

interface StubOptions {
  scopes?: string[];
  permissions?: string[];
  decide?: () => Promise<Response> | Response;
  runs?: Record<string, WorkflowRunDetail>;
}

function textResponse(body: string, mediaType: string) {
  return new Response(body, {
    status: 200,
    headers: { 'Content-Type': mediaType },
  });
}

function stubFetch(options: StubOptions = {}) {
  const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
    const url = String(input);
    if (url === '/api/auth/me') {
      return Promise.resolve(
        reply({
          mode: 'Network',
          actor: 'owner',
          scopes: options.scopes ?? ['read', 'run', 'approve'],
          permissions: options.permissions,
          kind: 'owner',
        }),
      );
    }
    if (url === '/api/projects?includeArchived=true&limit=200') {
      return Promise.resolve(reply(projects));
    }
    if (url === '/api/projects/project_1/approvals') {
      return Promise.resolve(reply([pendingEarly]));
    }
    if (url === '/api/projects/project_2/approvals') {
      return Promise.resolve(reply([pendingLate]));
    }
    if (url.startsWith('/api/runs/') && url.endsWith('/decision') && init?.method === 'POST') {
      return Promise.resolve(
        options.decide ? options.decide() : reply(runningEarly),
      );
    }
    if (url.startsWith('/api/runs/')) {
      const runId = url.slice('/api/runs/'.length);
      const runs = options.runs ?? {};
      const run =
        runId in runs
          ? runs[runId]
          : runId === 'run_early'
            ? waitingEarly
            : runId === 'run_late'
              ? waitingLate
              : null;
      return Promise.resolve(
        run ? reply(run) : reply({ error: 'Run not found.' }, 404),
      );
    }
    if (url === '/api/workflows/freelancer-onboarding-kit/1.0.0') {
      return Promise.resolve(reply(workflow));
    }
    if (url === '/api/projects/project_1/artifacts?limit=200&offset=0') {
      return Promise.resolve(reply(artifactPage(families)));
    }
    if (url === '/api/projects/project_2/artifacts?limit=200&offset=0') {
      return Promise.resolve(reply(artifactPage([])));
    }
    if (url in artifactDetails) {
      return Promise.resolve(reply(artifactDetails[url]));
    }
    if (url in contentBodies) {
      const content = contentBodies[url];
      return Promise.resolve(textResponse(content.body, content.mediaType));
    }
    return Promise.resolve(reply({ error: 'not found' }, 404));
  });
  vi.stubGlobal('fetch', fetchMock);
  return fetchMock;
}

function renderPage(entry = '/approvals') {
  return render(
    <MemoryRouter initialEntries={[entry]}>
      <Routes>
        <Route path="/approvals" element={<ApprovalsPage />} />
      </Routes>
    </MemoryRouter>,
  );
}

afterEach(() => vi.unstubAllGlobals());

describe('ApprovalsPage', () => {
  it('shows every waiting approval across projects, oldest first', async () => {
    const fetchMock = stubFetch();
    renderPage();

    expect(await screen.findByText('2 pending approvals, oldest first.')).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/projects?includeArchived=true&limit=200',
      expect.anything(),
    );
    const queue = screen.getByRole('region', { name: 'Pending approvals' });
    const items = within(queue).getAllByRole('button');
    expect(items).toHaveLength(2);
    expect(items[0]).toHaveTextContent('First project');
    expect(items[0]).toHaveTextContent('run_early');
    expect(items[0]).toHaveTextContent('Approve the revised documents');
    expect(items[1]).toHaveTextContent('Second project');
    expect(items[1]).toHaveTextContent('run_late');
    const runLinks = screen.getAllByRole('link', { name: 'Open run' });
    expect(runLinks.map((link) => link.getAttribute('href'))).toEqual([
      '/runs/run_early#step-review',
      '/runs/run_late#step-final-review',
    ]);
    const projectLinks = screen.getAllByRole('link', { name: 'Project' });
    expect(projectLinks.map((link) => link.getAttribute('href'))).toEqual([
      '/projects/project_1',
      '/projects/project_2',
    ]);
  });

  it('reviews the prompt and available subject, cover and readme without internal metadata', async () => {
    stubFetch();
    renderPage();

    await screen.findByText('2 pending approvals, oldest first.');
    await userEvent.click(screen.getByRole('button', { name: /run_early/ }));

    expect(await screen.findByRole('heading', { name: 'Review approval' })).toBeInTheDocument();
    await waitFor(() =>
      expect(
        screen.getByRole('region', { name: 'Approval review workspace' }),
      ).toHaveFocus(),
    );
    const review = screen.getByRole('region', { name: 'Review approval' });
    expect(
      within(review).getByText(
        'Approve the revised documents, cover and README before packaging?',
      ),
    ).toBeInTheDocument();
    expect(
      await within(screen.getByRole('region', { name: 'Subject' })).findByText(
        /"title": "The Quiet Part"/,
      ),
    ).toBeInTheDocument();
    expect(
      within(screen.getByRole('region', { name: 'Cover' })).getByText(/Cover art/),
    ).toBeInTheDocument();
    expect(
      within(screen.getByRole('region', { name: 'README' })).getByText(/Revised README/),
    ).toBeInTheDocument();

    expect(screen.getByRole('radio', { name: 'Approve' })).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: 'Reject' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Submit decision' })).toBeDisabled();
    expect(screen.queryByText(/secret\/path/)).not.toBeInTheDocument();
    expect(screen.queryByText(/token-123/)).not.toBeInTheDocument();
    expect(screen.queryByText(/models\//)).not.toBeInTheDocument();
  });

  it('opens a waiting approval from a run and step deep link', async () => {
    stubFetch();
    renderPage('/approvals?run=run_late&step=final-review');

    expect(await screen.findByRole('heading', { name: 'Review approval' })).toBeInTheDocument();
    expect(
      await within(screen.getByRole('region', { name: 'Review approval' })).findByText(
        'Approve the final package?',
      ),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: /run_late/ }),
    ).toHaveAttribute('aria-pressed', 'true');
  });

  it('requires a choice, submits once, removes the item and shows run state and next step', async () => {
    let resolveDecision: ((value: Response) => void) | undefined;
    const fetchMock = stubFetch({
      decide: () =>
        new Promise<Response>((resolve) => {
          resolveDecision = resolve;
        }),
    });
    renderPage();

    await screen.findByText('2 pending approvals, oldest first.');
    await userEvent.click(screen.getByRole('button', { name: /run_early/ }));
    await screen.findByRole('heading', { name: 'Review approval' });
    await userEvent.type(screen.getByLabelText('Note (optional)'), 'Looks good');
    await userEvent.click(screen.getByRole('radio', { name: 'Approve' }));

    const submit = screen.getByRole('button', { name: 'Submit decision' });
    expect(submit).toBeEnabled();
    const form = submit.closest('form')!;
    fireEvent.submit(form);
    fireEvent.submit(form);

    await waitFor(() =>
      expect(
        fetchMock.mock.calls.filter(
          ([url, init]) =>
            String(url) === '/api/runs/run_early/steps/review/decision' &&
            init?.method === 'POST',
        ),
      ).toHaveLength(1),
    );
    expect(fetchMock).toHaveBeenCalledWith(
      '/api/runs/run_early/steps/review/decision',
      expect.objectContaining({
        method: 'POST',
        body: JSON.stringify({ decision: 'approved', note: 'Looks good' }),
      }),
    );
    expect(screen.getByRole('button', { name: 'Submitting…' })).toBeDisabled();

    await act(async () => {
      resolveDecision?.(reply(runningEarly));
    });

    expect(await screen.findByRole('heading', { name: 'Decision recorded' })).toBeInTheDocument();
    expect(screen.getByText('You approved this step. The run can continue.')).toBeInTheDocument();
    expect(screen.getByText('Running')).toBeInTheDocument();
    expect(await screen.findByText('bundle')).toBeInTheDocument();
    const queue = screen.getByRole('region', { name: 'Pending approvals' });
    expect(within(queue).queryByText('run_early')).not.toBeInTheDocument();
    expect(within(queue).getByText('run_late')).toBeInTheDocument();
    expect(screen.getByText('1 pending approval, oldest first.')).toBeInTheDocument();
  });

  it('keeps the note, choice and item when the decision fails', async () => {
    stubFetch({
      decide: () =>
        reply({ error: 'Decision failed.' }, 500, {
          'X-Request-Id': 'req_decision',
        }),
    });
    renderPage();

    await screen.findByText('2 pending approvals, oldest first.');
    await userEvent.click(screen.getByRole('button', { name: /run_early/ }));
    await screen.findByRole('heading', { name: 'Review approval' });
    await userEvent.click(screen.getByRole('radio', { name: 'Reject' }));
    await userEvent.type(screen.getByLabelText('Note (optional)'), 'Needs a revision');
    await userEvent.click(screen.getByRole('button', { name: 'Submit decision' }));

    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Decision failed.');
    expect(alert).toHaveTextContent('req_decision');
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
    expect((screen.getByLabelText('Note (optional)') as HTMLTextAreaElement).value).toBe(
      'Needs a revision',
    );
    expect(screen.getByRole('radio', { name: 'Reject' })).toBeChecked();
    expect(
      within(screen.getByRole('region', { name: 'Pending approvals' })).getByRole('button', {
        name: /run_early/,
      }),
    ).toBeInTheDocument();
  });

  it('refreshes a closed or already-decided approval and removes it with a clear message', async () => {
    let closed = false;
    const fetchMock = stubFetch({
      runs: {
        get run_early() {
          return closed ? runningEarly : waitingEarly;
        },
      },
      decide: () => {
        closed = true;
        return reply({ error: 'This approval was already decided.' }, 409, {
          'X-Request-Id': 'req_stale',
        });
      },
    });
    renderPage();

    await screen.findByText('2 pending approvals, oldest first.');
    await userEvent.click(screen.getByRole('button', { name: /run_early/ }));
    await screen.findByRole('heading', { name: 'Review approval' });
    await userEvent.type(screen.getByLabelText('Note (optional)'), 'Hold for edits');
    await userEvent.click(screen.getByRole('radio', { name: 'Approve' }));
    await userEvent.click(screen.getByRole('button', { name: 'Submit decision' }));

    expect(
      await screen.findByRole('heading', { name: 'Approval no longer waiting' }),
    ).toBeInTheDocument();
    expect(screen.getByRole('alert')).toHaveTextContent('This approval was already decided.');
    expect(screen.getByRole('alert')).toHaveTextContent('req_stale');
    expect(screen.getByText('Running')).toBeInTheDocument();
    expect(
      screen.getByText('Your draft choice (Approve) was kept locally and not submitted.'),
    ).toBeInTheDocument();
    expect(screen.getByText('Hold for edits')).toBeInTheDocument();
    expect(
      within(screen.getByRole('region', { name: 'Pending approvals' })).queryByText('run_early'),
    ).not.toBeInTheDocument();
    expect(
      fetchMock.mock.calls.filter(
        ([url]) => String(url) === '/api/runs/run_early',
      ),
    ).toHaveLength(2);
  });

  it('records a rejection and shows the cancelled run state with no next step', async () => {
    stubFetch({ decide: () => reply(cancelledEarly) });
    renderPage();

    await screen.findByText('2 pending approvals, oldest first.');
    await userEvent.click(screen.getByRole('button', { name: /run_early/ }));
    await screen.findByRole('heading', { name: 'Review approval' });
    await userEvent.click(screen.getByRole('radio', { name: 'Reject' }));
    await userEvent.click(screen.getByRole('button', { name: 'Submit decision' }));

    expect(await screen.findByRole('heading', { name: 'Decision recorded' })).toBeInTheDocument();
    expect(screen.getByText('You rejected this step. The run was cancelled.')).toBeInTheDocument();
    expect(screen.getByText('Cancelled')).toBeInTheDocument();
    expect(screen.getByText('None. The run was cancelled.')).toBeInTheDocument();
    expect(
      within(screen.getByRole('region', { name: 'Pending approvals' })).queryByText('run_early'),
    ).not.toBeInTheDocument();
  });

  it('retries a failed content input and shows the recovered text', async () => {
    let failSubject = true;
    const base = stubFetch();
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) === contentLinks.subject && failSubject) {
        failSubject = false;
        return Promise.resolve(
          reply({ error: 'Subject content failed.' }, 500, {
            'X-Request-Id': 'req_subject',
          }),
        );
      }
      return base(input, init);
    });
    vi.stubGlobal('fetch', fetchMock);
    renderPage();

    await screen.findByText('2 pending approvals, oldest first.');
    await userEvent.click(screen.getByRole('button', { name: /run_early/ }));
    const alert = await screen.findByRole('alert');
    expect(alert).toHaveTextContent('Subject content failed.');
    expect(alert).toHaveTextContent('req_subject');
    expect(
      within(screen.getByRole('region', { name: 'Cover' })).getByText(/Cover art/),
    ).toBeInTheDocument();

    await userEvent.click(within(alert).getByRole('button', { name: 'Try again' }));
    expect(
      await within(screen.getByRole('region', { name: 'Subject' })).findByText(
        /"title": "The Quiet Part"/,
      ),
    ).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('loads the next step after a decision even when the workflow was still loading', async () => {
    const workflowUrl = '/api/workflows/freelancer-onboarding-kit/1.0.0';
    const base = stubFetch();
    let resolveWorkflow: ((value: Response) => void) | undefined;
    let workflowCalls = 0;
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) === workflowUrl) {
        workflowCalls += 1;
        if (workflowCalls === 1) {
          return new Promise<Response>((resolve) => {
            resolveWorkflow = resolve;
          });
        }
        return Promise.resolve(reply(workflow));
      }
      return base(input, init);
    });
    vi.stubGlobal('fetch', fetchMock);
    renderPage();

    await screen.findByText('2 pending approvals, oldest first.');
    await userEvent.click(screen.getByRole('button', { name: /run_early/ }));
    await screen.findByRole('heading', { name: 'Review approval' });
    await userEvent.click(screen.getByRole('radio', { name: 'Approve' }));
    await userEvent.click(screen.getByRole('button', { name: 'Submit decision' }));

    expect(await screen.findByRole('heading', { name: 'Decision recorded' })).toBeInTheDocument();
    expect(await screen.findByText('bundle')).toBeInTheDocument();
    expect(workflowCalls).toBeGreaterThanOrEqual(2);
    await act(async () => {
      resolveWorkflow?.(reply(workflow));
    });
  });

  it('shows an empty state when no approvals are waiting', async () => {
    const base = stubFetch();
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      if (url.endsWith('/approvals')) {
        return Promise.resolve(reply([]));
      }
      return base(input, init);
    });
    vi.stubGlobal('fetch', fetchMock);
    renderPage();

    expect(await screen.findByText('No approvals are waiting.')).toBeInTheDocument();
    expect(screen.queryByText(/pending approvals, oldest first/)).not.toBeInTheDocument();
  });

  it('explains the missing approve scope without decision controls', async () => {
    stubFetch({ scopes: ['read', 'run'] });
    renderPage();

    await screen.findByText('2 pending approvals, oldest first.');
    await userEvent.click(screen.getByRole('button', { name: /run_early/ }));

    expect(await screen.findByText('Permission required')).toBeInTheDocument();
    expect(screen.getByText(/read, run/)).toBeInTheDocument();
    expect(screen.queryByRole('radio', { name: 'Approve' })).not.toBeInTheDocument();
    expect(screen.queryByRole('radio', { name: 'Reject' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Submit decision' })).not.toBeInTheDocument();
  });

  it('uses approval.review permission when the API returns permissions', async () => {
    stubFetch({
      scopes: ['read', 'run', 'approve', 'admin'],
      permissions: ['project.read', 'workflow.read', 'artifact.read'],
    });
    renderPage();

    await screen.findByText('2 pending approvals, oldest first.');
    await userEvent.click(screen.getByRole('button', { name: /run_early/ }));

    expect(await screen.findByText('Permission required')).toBeInTheDocument();
    expect(
      screen.getByText(
        'Approving or rejecting needs the approval.review permission.',
      ),
    ).toBeInTheDocument();
    expect(screen.queryByRole('radio', { name: 'Approve' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Submit decision' })).not.toBeInTheDocument();
  });

  it('updates the queue and shows a warning when refresh finds stale approvals', async () => {
    let stale = false;
    const base = stubFetch();
    const fetchMock = vi.fn((input: RequestInfo | URL, init?: RequestInit) => {
      if (String(input) === '/api/projects/project_1/approvals' && stale) {
        return Promise.resolve(reply([]));
      }
      return base(input, init);
    });
    vi.stubGlobal('fetch', fetchMock);
    renderPage();

    await screen.findByText('2 pending approvals, oldest first.');
    await userEvent.click(screen.getByRole('button', { name: /run_early/ }));
    await screen.findByRole('heading', { name: 'Review approval' });
    stale = true;
    await userEvent.click(screen.getByRole('button', { name: 'Refresh' }));

    expect(
      await screen.findByText(
        /This approval is no longer waiting\. It may have been decided or closed\./,
      ),
    ).toBeInTheDocument();
    expect(screen.getByText('1 pending approval, oldest first.')).toBeInTheDocument();
    expect(
      within(screen.getByRole('region', { name: 'Pending approvals' })).getByRole('button', {
        name: /run_late/,
      }),
    ).toBeInTheDocument();
  });
});
