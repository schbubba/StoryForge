import { afterEach, describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter, Route, Routes } from 'react-router-dom';
import { reply } from '../test/reply';
import { WorkflowBuilderPage } from './WorkflowBuilderPage';

const permissions = [
  'project.read',
  'workflow.read',
  'workflow.write',
  'workflow.execute',
];

const draft = {
  draftId: 'draft-0123456789abcdef',
  schema: 'storyforge.workflow/v2',
  id: 'text-workflow',
  name: 'Text workflow',
  version: '1.0.0',
  description: 'Generates a text response from a short brief.',
  category: 'general',
  subcategory: null,
  metadata: {},
  requiredCapabilities: ['text-generation@1.0.0'],
  inputs: [
    {
      name: 'brief',
      model: 'models/request.yaml',
      required: true,
      description: 'The brief for the generated text.',
    },
  ],
  outputs: [
    {
      name: 'text',
      model: 'models/response.yaml',
      from: 'generate.text',
    },
  ],
  models: [
    {
      id: 'request',
      name: 'Request',
      version: '1.0.0',
      kind: 'object',
      description: 'The brief supplied to the text step.',
      path: 'models/request.yaml',
      fields: [
        {
          name: 'topic',
          type: 'string',
          required: true,
          description: 'What the output should cover.',
          constraints: {},
        },
      ],
    },
    {
      id: 'response',
      name: 'Response text',
      version: '1.0.0',
      kind: 'text',
      description: 'Generated response text.',
      path: 'models/response.yaml',
      fields: [],
    },
  ],
  steps: [
    {
      id: 'generate',
      type: 'text.generate',
      version: '1.0.0',
      description: 'Generate the response from the brief.',
      metadata: {},
      configuration: {
        instruction: 'Write a clear response from the brief.',
        template: '{{instruction}}\n\nBrief:\n{{request}}',
        format: 'text',
      },
      inputs: [
        {
          name: 'request',
          model: 'models/request.yaml',
          from: 'inputs.brief',
        },
      ],
      outputs: [{ name: 'text', model: 'models/response.yaml' }],
      dependsOn: [],
      when: null,
    },
  ],
  createdAt: '2026-12-19T00:00:00Z',
  updatedAt: '2026-12-19T00:00:00Z',
  publishedVersions: [],
};

const contracts = {
  stepTypes: [
    {
      id: 'text.generate',
      version: '1.0.0',
      purpose: 'Generate text',
      description: 'Generates text from a template.',
      inputs: [
        {
          name: 'request',
          kind: 'object',
          required: true,
          description: 'The request data for the template.',
        },
      ],
      outputs: [
        {
          name: 'text',
          kind: 'text',
          required: true,
          description: 'Generated text.',
        },
      ],
      configuration: [
        {
          name: 'instruction',
          type: 'string',
          required: true,
          description: 'Instruction for the model.',
          default: null,
          minimum: null,
          maximum: null,
        },
        {
          name: 'template',
          type: 'string',
          required: true,
          description: 'Prompt template with placeholders.',
          default: null,
          minimum: null,
          maximum: null,
        },
        {
          name: 'format',
          type: 'string',
          required: false,
          description: 'Expected response format: json or text.',
          default: 'text',
          minimum: null,
          maximum: null,
        },
        {
          name: 'maxTokens',
          type: 'integer',
          required: false,
          description: 'Maximum tokens in the response.',
          default: '1024',
          minimum: 256,
          maximum: 65536,
        },
      ],
      execution: { runtime: 'python', capabilities: ['text-generation'] },
      validation: [
        {
          id: 'template-placeholders',
          description: 'Template placeholders must name an input or config value.',
        },
      ],
      serviceKindPrefix: 'inference',
      operation: 'chat',
      templateNames: ['instruction'],
    },
  ],
  capabilities: [
    {
      id: 'text-generation',
      version: '1.0.0',
      description: 'Text generation through a provider or connection.',
    },
  ],
};

const summary = {
  id: 'text-workflow',
  name: 'Text workflow',
  version: '1.0.0',
  description: 'Generates a text response from a short brief.',
  category: 'general',
  subcategory: null,
  path: 'text-workflow-v1.0.0',
  metadata: {},
  scope: 'organization' as const,
};

const publishedDetail = {
  ...summary,
  schema: 'storyforge.workflow/v2',
  runtimeContract: 'storyforge.workflow-runtime/v1',
  requiredCapabilities: ['text-generation@1.0.0'],
  inputs: [],
  outputs: [],
  models: [],
  steps: [],
};

const templates = [
  {
    id: 'blank',
    name: 'Blank workflow',
    description: 'Start with no models, inputs or steps.',
  },
  {
    id: 'text-generation',
    name: 'Text generation starter',
    description: 'One input, one model, one text.generate step.',
  },
];

function baseFetch(overrides?: {
  state?: { validation?: unknown; drafts?: unknown[]; published?: boolean };
  permissions?: string[];
  scopes?: string[];
  packages?: unknown[];
  versions?: unknown[];
}) {
  const state = overrides?.state ?? {};
  state.validation ??= { valid: true, diagnostics: [] };
  state.drafts ??= [];
  const calls: { url: string; method: string; body: unknown }[] = [];
  const fetchMock = vi.fn(
    (input: RequestInfo | URL, init?: RequestInit) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      const body =
        typeof init?.body === 'string' ? JSON.parse(init.body) : init?.body;
      calls.push({ url, method, body });
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            mode: 'Local',
            actor: 'owner',
            scopes: overrides?.scopes ?? ['read', 'run', 'approve', 'admin'],
            permissions: overrides?.permissions ?? permissions,
            kind: 'user',
          }),
        );
      }
      if (url === '/api/workflow-builder/templates') {
        return Promise.resolve(reply(templates));
      }
      if (url === '/api/workflow-builder/drafts' && method === 'GET') {
        return Promise.resolve(reply(state.drafts));
      }
      if (url === '/api/workflow-builder/drafts' && method === 'POST') {
        state.drafts = [
          {
            draftId: draft.draftId,
            id: draft.id,
            name: draft.name,
            version: draft.version,
            description: draft.description,
            createdAt: draft.createdAt,
            updatedAt: draft.updatedAt,
            publishedVersions: [],
          },
        ];
        return Promise.resolve(
          reply(draft, 201, { ETag: '"draft-etag-1"' }),
        );
      }
      if (url === '/api/workflow-builder/drafts/draft-0123456789abcdef' && method === 'GET') {
        return Promise.resolve(
          reply(draft, 200, { ETag: '"draft-etag-1"' }),
        );
      }
      if (url === '/api/workflow-builder/drafts/draft-0123456789abcdef' && method === 'PUT') {
        return Promise.resolve(
          reply({ ...draft, ...(body as object) }, 200, {
            ETag: '"draft-etag-2"',
          }),
        );
      }
      if (url === '/api/workflow-builder/drafts/draft-0123456789abcdef/validate') {
        return Promise.resolve(reply(state.validation));
      }
      if (url === '/api/workflow-builder/drafts/draft-0123456789abcdef/publish') {
        state.published = true;
        return Promise.resolve(
          reply(
            {
              id: draft.id,
              version: draft.version,
              name: draft.name,
              path: 'text-workflow-v1.0.0',
            },
            201,
          ),
        );
      }
      if (url === '/api/workflow-builder/drafts/draft-0123456789abcdef/test') {
        return Promise.resolve(
          reply({ runId: 'run_test', status: 'queued' }, 202),
        );
      }
      if (
        url === '/api/workflow-builder/drafts/draft-0123456789abcdef/export'
      ) {
        return Promise.resolve(
          reply({
            fileName: 'text-workflow-1.0.0.zip',
            contentType: 'application/zip',
            contentBase64: btoa('PK'),
          }),
        );
      }
      if (url === '/api/workflow-builder/versions/text-workflow') {
        return Promise.resolve(
          reply(overrides?.versions ?? (state.published ? [summary] : [])),
        );
      }
      if (url === '/api/workflows/text-workflow/1.0.0') {
        return Promise.resolve(reply(publishedDetail));
      }
      if (url === '/api/workflows') {
        return Promise.resolve(
          reply({ packages: overrides?.packages ?? [], diagnostics: [] }),
        );
      }
      if (url === '/api/workflow-contracts') {
        return Promise.resolve(reply(contracts));
      }
      if (url.startsWith('/api/projects?')) {
        return Promise.resolve(
          reply([
            {
              projectId: 'project_1',
              name: 'First project',
              description: null,
              status: 'active',
              runCount: 0,
              createdAt: '2026-12-19T00:00:00Z',
              updatedAt: '2026-12-19T00:00:00Z',
            },
          ]),
        );
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    },
  );
  vi.stubGlobal('fetch', fetchMock);
  return { fetchMock, calls, state };
}

function renderPage(entry = '/workflow-builder') {
  return render(
    <MemoryRouter initialEntries={[entry]}>
      <Routes>
        <Route path="/workflow-builder" element={<WorkflowBuilderPage />} />
        <Route path="/runs/:runId" element={<p>run page</p>} />
      </Routes>
    </MemoryRouter>,
  );
}

afterEach(() => {
  vi.unstubAllGlobals();
});

describe('WorkflowBuilderPage', () => {
  it('creates a draft, saves it, shows validation diagnostics and publishes a version', async () => {
    const state = {
      validation: {
        valid: false,
        diagnostics: [
          {
            code: 'step.config-missing',
            severity: 'error',
            message: "Step 'generate' needs configuration 'instruction'.",
            stepId: 'generate',
            modelId: null,
            file: 'workflow.yaml',
          },
          {
            code: 'builder.credential-field',
            severity: 'warning',
            message: 'Model description looks like a credential field.',
            stepId: null,
            modelId: 'request',
            file: null,
          },
        ],
      },
    } as { validation: unknown; drafts: unknown[]; published?: boolean };
    const { calls } = baseFetch({ state });

    renderPage();

    await screen.findByRole('button', { name: 'Create draft' });
    await userEvent.click(screen.getByRole('button', { name: 'Create draft' }));

    expect(
      await screen.findByRole('heading', { name: 'Text workflow' }),
    ).toBeInTheDocument();
    expect(screen.getByText(/1\. generate/)).toBeInTheDocument();
    expect(
      screen.getByText(/Template placeholders must name an input or config value\./),
    ).toBeInTheDocument();
    expect(
      screen.getByText(/Credentials are stored in Connections, never in this workflow\./),
    ).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Validate' }));

    expect(await screen.findByText('Validation failed')).toBeInTheDocument();
    const stepDiagnostics = await screen.findAllByText(
      /Step 'generate' needs configuration 'instruction'\./,
    );
    expect(stepDiagnostics.length).toBeGreaterThanOrEqual(2);
    expect(
      screen.getAllByText(/Model description looks like a credential field\./).length,
    ).toBeGreaterThanOrEqual(1);
    const savedCall = calls.find(
      (call) =>
        call.url === '/api/workflow-builder/drafts/draft-0123456789abcdef' &&
        call.method === 'PUT',
    );
    expect(savedCall).toBeDefined();
    expect((savedCall!.body as { id: string }).id).toBe('text-workflow');

    await userEvent.click(
      screen.getByRole('button', { name: 'Publish version' }),
    );
    expect(
      await screen.findByText(
        /Published text-workflow@1\.0\.0 for this organization\./,
      ),
    ).toBeInTheDocument();
    expect(
      await screen.findByText(/text-workflow@1\.0\.0 — Text workflow/),
    ).toBeInTheDocument();
    expect(
      calls.some(
        (call) =>
          call.url === '/api/workflow-builder/drafts/draft-0123456789abcdef/publish' &&
          call.method === 'POST',
      ),
    ).toBe(true);
  });

  it('starts a draft test run with typed inputs and reports input errors first', async () => {
    const state = {
      drafts: [
        {
          draftId: draft.draftId,
          id: draft.id,
          name: draft.name,
          version: draft.version,
          description: draft.description,
          createdAt: draft.createdAt,
          updatedAt: draft.updatedAt,
          publishedVersions: [],
        },
      ],
    } as { drafts: unknown[]; validation?: unknown; published?: boolean };
    const { calls } = baseFetch({ state });

    renderPage();

    const savedDraft = await screen.findByRole('button', {
      name: /Text workflow/i,
    });
    await userEvent.click(savedDraft);
    await screen.findByRole('heading', { name: 'Text workflow' });

    const testInput = screen.getByLabelText(/^brief required/);
    await userEvent.clear(testInput);
    await userEvent.click(
      screen.getByRole('button', { name: 'Start draft test run' }),
    );
    expect(
      await screen.findByText('Input "brief" is required.'),
    ).toBeInTheDocument();
    expect(
      calls.some((call) => call.url.endsWith('/test')),
    ).toBe(false);

    await userEvent.type(testInput, '{{"topic":"Tides"}');
    await userEvent.click(
      screen.getByRole('button', { name: 'Start draft test run' }),
    );

    expect(
      await screen.findByText(
        'Draft test run started for 1.0.0 with a draft test version.',
      ),
    ).toBeInTheDocument();
    const openRun = await screen.findByRole('link', {
      name: 'Open test run',
    });
    expect(openRun).toHaveAttribute('href', '/runs/run_test');
    const testCall = calls.find((call) => call.url.endsWith('/test'));
    expect(testCall).toBeDefined();
    expect(testCall!.body).toEqual({
      projectId: 'project_1',
      inputs: { brief: { topic: 'Tides' } },
    });
  });

  it('imports a package archive as a draft and exports a canonical draft zip', async () => {
    const state = { drafts: [] } as {
      drafts: unknown[];
      validation?: unknown;
      published?: boolean;
    };
    const { calls } = baseFetch({ state });
    const createObjectURL = vi.fn(() => 'blob:builder-export');
    const revokeObjectURL = vi.fn();
    const anchorClick = vi
      .spyOn(HTMLAnchorElement.prototype, 'click')
      .mockImplementation(() => {});
    Object.defineProperty(URL, 'createObjectURL', {
      configurable: true,
      value: createObjectURL,
    });
    Object.defineProperty(URL, 'revokeObjectURL', {
      configurable: true,
      value: revokeObjectURL,
    });
    const fetchStub = vi.mocked(globalThis.fetch);
    const base = fetchStub.getMockImplementation()!;
    fetchStub.mockImplementation((input, init) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      const body =
        typeof init?.body === 'string' ? JSON.parse(init.body) : init?.body;
      if (url === '/api/workflow-builder/import' && method === 'POST') {
        calls.push({ url, method, body });
        return Promise.resolve(
          reply(
            {
              ...draft,
              draftId: 'draft-fedcba9876543210',
              name: 'Imported workflow',
            },
            201,
          ),
        );
      }
      if (
        url === '/api/workflow-builder/drafts/draft-fedcba9876543210' &&
        method === 'PUT'
      ) {
        calls.push({ url, method, body });
        return Promise.resolve(
          reply({ ...draft, ...(body as object), draftId: 'draft-fedcba9876543210' }),
        );
      }
      if (
        url === '/api/workflow-builder/drafts/draft-fedcba9876543210/export' &&
        method === 'GET'
      ) {
        calls.push({ url, method, body: null });
        return Promise.resolve(
          reply({
            fileName: 'imported-workflow.zip',
            contentType: 'application/zip',
            contentBase64: btoa('PK'),
          }),
        );
      }
      return base(input, init);
    });

    renderPage();
    await screen.findByRole('button', { name: 'Import as draft' });

    const bytes = new TextEncoder().encode('PK');
    const file = new File([bytes], 'package.zip', {
      type: 'application/zip',
    });
    Object.defineProperty(file, 'arrayBuffer', {
      value: async () =>
        bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength),
    });
    const input = screen.getByLabelText(/Workflow package zip archive/i);
    await userEvent.upload(input, file);
    await userEvent.click(
      screen.getByRole('button', { name: 'Import as draft' }),
    );

    expect(
      await screen.findByRole('heading', { name: 'Imported workflow' }),
    ).toBeInTheDocument();
    const importCall = calls.find(
      (call) => call.url === '/api/workflow-builder/import',
    );
    expect(importCall?.body).toEqual({
      fileName: 'package.zip',
      contentBase64: 'UEs=',
    });

    await userEvent.click(screen.getByRole('button', { name: 'Export zip' }));
    await waitFor(() => expect(anchorClick).toHaveBeenCalled());
    expect(createObjectURL).toHaveBeenCalled();
    expect(calls.some((call) => call.url.endsWith('/draft-fedcba9876543210/export'))).toBe(
      true,
    );
    anchorClick.mockRestore();
  });

  it('validates and exports a saved draft in read-only mode without saving', async () => {
    const state = {
      drafts: [
        {
          draftId: draft.draftId,
          id: draft.id,
          name: draft.name,
          version: draft.version,
          description: draft.description,
          createdAt: draft.createdAt,
          updatedAt: draft.updatedAt,
          publishedVersions: [],
        },
      ],
    } as { drafts: unknown[]; validation?: unknown; published?: boolean };
    const { calls } = baseFetch({
      state,
      versions: [summary],
      permissions: ['workflow.read', 'project.read'],
      scopes: ['read'],
    });
    const anchorClick = vi
      .spyOn(HTMLAnchorElement.prototype, 'click')
      .mockImplementation(() => {});
    Object.defineProperty(URL, 'createObjectURL', {
      configurable: true,
      value: vi.fn(() => 'blob:builder-export'),
    });
    Object.defineProperty(URL, 'revokeObjectURL', {
      configurable: true,
      value: vi.fn(),
    });

    renderPage();

    const savedDraft = await screen.findByRole('button', {
      name: /Text workflow/i,
    });
    await userEvent.click(savedDraft);
    await screen.findByRole('heading', { name: 'Text workflow' });

    const versionsSection = await screen.findByRole('region', {
      name: 'Published versions',
    });
    expect(
      await within(versionsSection).findByText('Organization'),
    ).toBeInTheDocument();
    expect(
      screen
        .getAllByRole('button', { name: 'Save draft' })
        .every((button) => button.hasAttribute('disabled')),
    ).toBe(true);
    expect(
      screen.getByRole('button', { name: 'Publish version' }),
    ).toBeDisabled();

    await userEvent.click(screen.getByRole('button', { name: 'Validate' }));
    expect(await screen.findByText('Validation passed')).toBeInTheDocument();
    expect(calls.some((call) => call.method === 'PUT')).toBe(false);

    await userEvent.click(screen.getByRole('button', { name: 'Export zip' }));
    await waitFor(() =>
      expect(
        calls.some((call) => call.url.endsWith('/export')),
      ).toBe(true),
    );
    expect(anchorClick).toHaveBeenCalled();
    expect(calls.some((call) => call.method === 'PUT')).toBe(false);
    anchorClick.mockRestore();
  });

  it('shows scope labels, organization wording and version scope', async () => {
    const state = {
      drafts: [
        {
          draftId: draft.draftId,
          id: draft.id,
          name: draft.name,
          version: draft.version,
          description: draft.description,
          createdAt: draft.createdAt,
          updatedAt: draft.updatedAt,
          publishedVersions: ['1.0.0'],
        },
      ],
    } as { drafts: unknown[]; validation?: unknown; published?: boolean };
    baseFetch({
      state,
      versions: [summary],
      packages: [
        {
          ...summary,
          id: 'shared-workflow',
          name: 'Shared workflow',
          scope: 'installation' as const,
        },
        {
          ...summary,
          id: 'org-workflow',
          name: 'Organization workflow',
          scope: 'organization',
        },
      ],
    });

    renderPage('/workflow-builder?draft=draft-0123456789abcdef');

    expect(
      await screen.findByText(/Copying creates an editable draft for this organization\./),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('option', {
        name: 'shared-workflow@1.0.0 — Shared workflow (Installation)',
      }),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('option', {
        name: 'org-workflow@1.0.0 — Organization workflow (Organization)',
      }),
    ).toBeInTheDocument();
    expect(
      screen.getByText(/Imports a package zip as a draft in this organization\./),
    ).toBeInTheDocument();
    const versionsSection = await screen.findByRole('region', {
      name: 'Published versions',
    });
    expect(
      await within(versionsSection).findByText('Organization'),
    ).toBeInTheDocument();
    await userEvent.click(
      within(versionsSection).getByRole('button', { name: 'View version' }),
    );
    expect(
      await within(versionsSection).findByText('storyforge.workflow-runtime/v1'),
    ).toBeInTheDocument();
    expect(
      within(versionsSection).getAllByText('Organization').length,
    ).toBeGreaterThanOrEqual(1);
  });

  it('shows reserved installation id and duplicate version conflict messages', async () => {
    const state = {
      drafts: [
        {
          draftId: draft.draftId,
          id: draft.id,
          name: draft.name,
          version: draft.version,
          description: draft.description,
          createdAt: draft.createdAt,
          updatedAt: draft.updatedAt,
          publishedVersions: [],
        },
      ],
    } as { drafts: unknown[]; validation?: unknown; published?: boolean };
    baseFetch({ state });
    const fetchStub = vi.mocked(globalThis.fetch);
    const base = fetchStub.getMockImplementation()!;
    let conflict = 'Workflow id \'example-story\' is reserved by an installation package. Choose a new id.';
    fetchStub.mockImplementation((input, init) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (
        url === '/api/workflow-builder/drafts/draft-0123456789abcdef/publish' &&
        method === 'POST'
      ) {
        return Promise.resolve(reply({ error: conflict }, 409));
      }
      return base(input, init);
    });

    renderPage();
    await userEvent.click(
      await screen.findByRole('button', { name: /Text workflow/i }),
    );
    await screen.findByRole('heading', { name: 'Text workflow' });
    await userEvent.click(
      screen.getByRole('button', { name: 'Publish version' }),
    );
    expect(
      await screen.findByText(/reserved by an installation package\. Choose a new id\./),
    ).toBeInTheDocument();

    conflict =
      "Workflow 'text-workflow@1.0.0' is already published and cannot be overwritten. Change the version to publish a new version.";
    await userEvent.click(
      screen.getByRole('button', { name: 'Publish version' }),
    );
    expect(
      await screen.findByText(/already published and cannot be overwritten\./),
    ).toBeInTheDocument();
  });

  it('shows a 404 draft as not found in the active organization', async () => {
    baseFetch({ state: { drafts: [] } });
    const fetchStub = vi.mocked(globalThis.fetch);
    const base = fetchStub.getMockImplementation()!;
    fetchStub.mockImplementation((input, init) => {
      const url = String(input);
      if (url === '/api/workflow-builder/drafts/missing-draft') {
        return Promise.resolve(
          reply(
            { error: "Workflow draft 'missing-draft' was not found." },
            404,
            { 'X-Request-Id': 'req_missing_draft' },
          ),
        );
      }
      return base(input, init);
    });

    renderPage('/workflow-builder?draft=missing-draft');

    expect(
      await screen.findByText(
        'This workflow draft was not found in the active organization.',
      ),
    ).toBeInTheDocument();
    expect(screen.getByText(/req_missing_draft/)).toBeInTheDocument();
  });

  it('shows a read-only session without write controls when workflow.write is absent', async () => {
    const baseFetchMock = vi.fn((input: RequestInfo | URL) => {
      const url = String(input);
      if (url === '/api/auth/me') {
        return Promise.resolve(
          reply({
            mode: 'Local',
            actor: 'viewer',
            scopes: ['read'],
            permissions: ['workflow.read', 'project.read'],
            kind: 'user',
          }),
        );
      }
      if (url === '/api/workflow-builder/templates') {
        return Promise.resolve(reply(templates));
      }
      if (url === '/api/workflow-builder/drafts') {
        return Promise.resolve(reply([]));
      }
      if (url === '/api/workflows') {
        return Promise.resolve(reply({ packages: [], diagnostics: [] }));
      }
      if (url === '/api/workflow-contracts') {
        return Promise.resolve(reply(contracts));
      }
      if (url.startsWith('/api/projects?')) {
        return Promise.resolve(reply([]));
      }
      return Promise.resolve(reply({ error: 'not found' }, 404));
    });
    vi.stubGlobal('fetch', baseFetchMock);

    renderPage();

    expect(
      await screen.findByText(/Read-only session/i),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: 'Create draft' }),
    ).not.toBeInTheDocument();
  });

  it('asks before it discards unsaved edits when another draft opens', async () => {
    const secondDraft = {
      ...draft,
      draftId: 'draft-second',
      id: 'second-workflow',
      name: 'Second workflow',
    };
    const draftSummary = {
      draftId: draft.draftId,
      id: draft.id,
      name: draft.name,
      version: draft.version,
      description: draft.description,
      createdAt: draft.createdAt,
      updatedAt: draft.updatedAt,
      publishedVersions: [],
    };
    const state = {
      drafts: [
        draftSummary,
        {
          ...draftSummary,
          draftId: secondDraft.draftId,
          id: secondDraft.id,
          name: secondDraft.name,
        },
      ],
    } as { drafts: unknown[]; validation?: unknown; published?: boolean };
    const { calls } = baseFetch({ state });
    const fetchStub = vi.mocked(globalThis.fetch);
    const base = fetchStub.getMockImplementation()!;
    fetchStub.mockImplementation((input, init) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (
        url === `/api/workflow-builder/drafts/${secondDraft.draftId}` &&
        method === 'GET'
      ) {
        calls.push({ url, method, body: null });
        return Promise.resolve(reply(secondDraft));
      }
      if (url === `/api/workflow-builder/versions/${secondDraft.id}`) {
        return Promise.resolve(reply([]));
      }
      return base(input, init);
    });

    renderPage(`/workflow-builder?draft=${draft.draftId}`);
    const nameInput = await screen.findByLabelText('Workflow name');
    await userEvent.clear(nameInput);
    await userEvent.type(nameInput, 'Edited workflow');
    expect(
      await screen.findByText(/Unsaved changes\. Select Save draft to keep them/),
    ).toBeInTheDocument();

    const secondButton = screen.getByRole('button', {
      name: /Second workflow/,
    });
    await userEvent.click(secondButton);
    const dialog = await screen.findByRole('dialog', {
      name: 'Discard unsaved changes?',
    });
    expect(
      within(dialog).getByText(/continue with opening another draft/),
    ).toBeInTheDocument();
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(
      screen.queryByRole('dialog', { name: 'Discard unsaved changes?' }),
    ).not.toBeInTheDocument();
    expect(screen.getByLabelText('Workflow name')).toHaveValue(
      'Edited workflow',
    );
    expect(
      calls.some(
        (call) =>
          call.url === `/api/workflow-builder/drafts/${secondDraft.draftId}`,
      ),
    ).toBe(false);

    await userEvent.click(secondButton);
    await userEvent.click(
      await screen.findByRole('button', { name: 'Discard and continue' }),
    );
    expect(
      await screen.findByRole('heading', { name: 'Second workflow' }),
    ).toBeInTheDocument();
  });

  it('keeps an unsaved edit after a failed save and lets the user retry', async () => {
    const state = {
      drafts: [
        {
          draftId: draft.draftId,
          id: draft.id,
          name: draft.name,
          version: draft.version,
          description: draft.description,
          createdAt: draft.createdAt,
          updatedAt: draft.updatedAt,
          publishedVersions: [],
        },
      ],
    } as { drafts: unknown[]; validation?: unknown; published?: boolean };
    baseFetch({ state });
    const fetchStub = vi.mocked(globalThis.fetch);
    const base = fetchStub.getMockImplementation()!;
    let saveAttempts = 0;
    fetchStub.mockImplementation((input, init) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (
        url === `/api/workflow-builder/drafts/${draft.draftId}` &&
        method === 'PUT'
      ) {
        saveAttempts += 1;
        if (saveAttempts === 1) {
          return Promise.resolve(
            reply(
              { error: 'The draft could not be saved. Check the host and try again.' },
              500,
              { 'X-Request-Id': 'req_save_fail' },
            ),
          );
        }
      }
      return base(input, init);
    });

    renderPage(`/workflow-builder?draft=${draft.draftId}`);
    const nameInput = await screen.findByLabelText('Workflow name');
    await userEvent.clear(nameInput);
    await userEvent.type(nameInput, 'Edited workflow');

    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(
      await screen.findByText(
        'The draft could not be saved. Check the host and try again.',
      ),
    ).toBeInTheDocument();
    expect(screen.getByText(/req_save_fail/)).toBeInTheDocument();
    expect(screen.getByLabelText('Workflow name')).toHaveValue(
      'Edited workflow',
    );
    expect(
      screen.getByText(/Unsaved changes\. Select Save draft to keep them/),
    ).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(await screen.findByText('Draft saved.')).toBeInTheDocument();
    await waitFor(() =>
      expect(
        screen.queryByText(/Unsaved changes\. Select Save draft to keep them/),
      ).not.toBeInTheDocument(),
    );
    expect(saveAttempts).toBe(2);
  });

  it('keeps edits and reloads the latest draft after a stale save conflict', async () => {
    const state = {
      drafts: [
        {
          draftId: draft.draftId,
          id: draft.id,
          name: draft.name,
          version: draft.version,
          description: draft.description,
          createdAt: draft.createdAt,
          updatedAt: draft.updatedAt,
          publishedVersions: [],
        },
      ],
    } as { drafts: unknown[]; validation?: unknown; published?: boolean };
    baseFetch({ state });
    const fetchStub = vi.mocked(globalThis.fetch);
    const base = fetchStub.getMockImplementation()!;
    let currentDraft = { ...draft };
    let currentEtag = '"draft-etag-1"';
    const putIfMatch: (string | null)[] = [];
    fetchStub.mockImplementation((input, init) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (
        url === `/api/workflow-builder/drafts/${draft.draftId}` &&
        method === 'GET'
      ) {
        return Promise.resolve(reply(currentDraft, 200, { ETag: currentEtag }));
      }
      if (
        url === `/api/workflow-builder/drafts/${draft.draftId}` &&
        method === 'PUT'
      ) {
        const headers = new Headers(init?.headers as HeadersInit);
        const ifMatch = headers.get('If-Match');
        putIfMatch.push(ifMatch);
        if (ifMatch !== currentEtag) {
          return Promise.resolve(
            reply(
              {
                error:
                  'The workflow draft changed since you read it. Reload the latest draft and apply your edits again.',
              },
              412,
              { 'X-Request-Id': 'req_conflict' },
            ),
          );
        }
        const body =
          typeof init?.body === 'string'
            ? (JSON.parse(init.body) as object)
            : {};
        currentDraft = { ...currentDraft, ...body };
        return Promise.resolve(reply(currentDraft, 200, { ETag: currentEtag }));
      }
      return base(input, init);
    });

    renderPage(`/workflow-builder?draft=${draft.draftId}`);
    const nameInput = await screen.findByLabelText('Workflow name');
    await userEvent.clear(nameInput);
    await userEvent.type(nameInput, 'Local edit');

    currentDraft = { ...currentDraft, name: 'Other session edit' };
    currentEtag = '"draft-etag-2"';
    await userEvent.click(screen.getByRole('button', { name: 'Save draft' }));
    expect(
      await screen.findByText(/The workflow draft changed since you read it\./),
    ).toBeInTheDocument();
    expect(screen.getByText(/req_conflict/)).toBeInTheDocument();
    expect(screen.getByLabelText('Workflow name')).toHaveValue('Local edit');
    expect(putIfMatch).toContain('"draft-etag-1"');

    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(
      await screen.findByText('Loaded the latest saved draft.'),
    ).toBeInTheDocument();
    expect(screen.getByLabelText('Workflow name')).toHaveValue(
      'Other session edit',
    );
    expect(
      screen.queryByText(/Unsaved changes\. Select Save draft to keep them/),
    ).not.toBeInTheDocument();
  });

  it('keeps the selected archive after a failed import and retries it', async () => {
    const state = { drafts: [] } as {
      drafts: unknown[];
      validation?: unknown;
      published?: boolean;
    };
    baseFetch({ state });
    const fetchStub = vi.mocked(globalThis.fetch);
    const base = fetchStub.getMockImplementation()!;
    let importAttempts = 0;
    fetchStub.mockImplementation((input, init) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (url === '/api/workflow-builder/import' && method === 'POST') {
        importAttempts += 1;
        if (importAttempts === 1) {
          return Promise.resolve(
            reply(
              {
                error:
                  'The package archive could not be read: missing workflow.yaml.',
              },
              400,
            ),
          );
        }
        return Promise.resolve(
          reply(
            {
              ...draft,
              draftId: 'draft-imported-after-retry',
              name: 'Imported after retry',
            },
            201,
          ),
        );
      }
      if (
        url === '/api/workflow-builder/drafts/draft-imported-after-retry' &&
        method === 'PUT'
      ) {
        return Promise.resolve(
          reply({ ...draft, ...(init?.body ? JSON.parse(String(init.body)) as object : {}), draftId: 'draft-imported-after-retry', name: 'Imported after retry' }),
        );
      }
      return base(input, init);
    });

    renderPage();
    await screen.findByRole('button', { name: 'Import as draft' });
    const bytes = new TextEncoder().encode('PK');
    const file = new File([bytes], 'broken.zip', { type: 'application/zip' });
    Object.defineProperty(file, 'arrayBuffer', {
      value: async () =>
        bytes.buffer.slice(bytes.byteOffset, bytes.byteOffset + bytes.byteLength),
    });
    const input = screen.getByLabelText(/Workflow package zip archive/i);
    await userEvent.upload(input, file);
    await userEvent.click(
      screen.getByRole('button', { name: 'Import as draft' }),
    );

    expect(
      await screen.findByText(
        'The package archive could not be read: missing workflow.yaml.',
      ),
    ).toBeInTheDocument();
    expect((input as HTMLInputElement).files?.length).toBe(1);
    expect(
      screen.getByRole('button', { name: 'Import as draft' }),
    ).toBeEnabled();

    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(
      await screen.findByRole('heading', { name: 'Imported after retry' }),
    ).toBeInTheDocument();
    expect(importAttempts).toBe(2);
  });

  it('shows draft-test start failures with the refreshed validation diagnostics', async () => {
    const state = {
      drafts: [
        {
          draftId: draft.draftId,
          id: draft.id,
          name: draft.name,
          version: draft.version,
          description: draft.description,
          createdAt: draft.createdAt,
          updatedAt: draft.updatedAt,
          publishedVersions: [],
        },
      ],
      validation: {
        valid: false,
        diagnostics: [
          {
            code: 'step.config-missing',
            severity: 'error',
            message: "Step 'generate' needs configuration 'instruction'.",
            stepId: 'generate',
            modelId: null,
            file: 'workflow.yaml',
          },
        ],
      },
    } as { drafts: unknown[]; validation?: unknown; published?: boolean };
    baseFetch({ state });
    const fetchStub = vi.mocked(globalThis.fetch);
    const base = fetchStub.getMockImplementation()!;
    fetchStub.mockImplementation((input, init) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (
        url === `/api/workflow-builder/drafts/${draft.draftId}/test` &&
        method === 'POST'
      ) {
        return Promise.resolve(
          reply(
            {
              error: 'Draft test run could not start because validation failed.',
              diagnostics: [
                {
                  code: 'step.config-missing',
                  severity: 'error',
                  message: "Step 'generate' needs configuration 'instruction'.",
                  stepId: 'generate',
                  modelId: null,
                  file: 'workflow.yaml',
                },
              ],
            },
            400,
          ),
        );
      }
      return base(input, init);
    });

    renderPage(`/workflow-builder?draft=${draft.draftId}`);
    await screen.findByLabelText(/^brief required/);
    await userEvent.click(
      screen.getByRole('button', { name: 'Start draft test run' }),
    );

    expect(
      await screen.findByText(
        'Draft test run could not start because validation failed.',
      ),
    ).toBeInTheDocument();
    expect(await screen.findAllByText('Validation failed')).toHaveLength(1);
    expect(
      screen.getAllByText(
        /Step 'generate' needs configuration 'instruction'\./,
      ).length,
    ).toBeGreaterThanOrEqual(2);
  });

  it('confirms draft deletion, keeps the draft on failure and clears it on success', async () => {
    const state = {
      drafts: [
        {
          draftId: draft.draftId,
          id: draft.id,
          name: draft.name,
          version: draft.version,
          description: draft.description,
          createdAt: draft.createdAt,
          updatedAt: draft.updatedAt,
          publishedVersions: [],
        },
      ],
    } as { drafts: unknown[]; validation?: unknown; published?: boolean };
    baseFetch({ state });
    const fetchStub = vi.mocked(globalThis.fetch);
    const base = fetchStub.getMockImplementation()!;
    let deleteAttempts = 0;
    fetchStub.mockImplementation((input, init) => {
      const url = String(input);
      const method = (init?.method ?? 'GET').toUpperCase();
      if (
        url === `/api/workflow-builder/drafts/${draft.draftId}` &&
        method === 'DELETE'
      ) {
        deleteAttempts += 1;
        if (deleteAttempts === 1) {
          return Promise.resolve(
            reply({ error: 'The draft could not be deleted. Try again.' }, 409),
          );
        }
        state.drafts = [];
        return Promise.resolve(reply(null, 204));
      }
      return base(input, init);
    });

    renderPage(`/workflow-builder?draft=${draft.draftId}`);
    await screen.findByRole('heading', { name: 'Text workflow' });

    await userEvent.click(screen.getByRole('button', { name: 'Delete draft' }));
    let dialog = await screen.findByRole('dialog', { name: 'Delete draft?' });
    await userEvent.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(
      screen.queryByRole('dialog', { name: 'Delete draft?' }),
    ).not.toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Text workflow' })).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Delete draft' }));
    dialog = await screen.findByRole('dialog', { name: 'Delete draft?' });
    await userEvent.click(
      within(dialog).getByRole('button', { name: 'Delete draft' }),
    );
    expect(
      await screen.findByText('The draft could not be deleted. Try again.'),
    ).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: 'Text workflow' })).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Delete draft' }));
    dialog = await screen.findByRole('dialog', { name: 'Delete draft?' });
    await userEvent.click(
      within(dialog).getByRole('button', { name: 'Delete draft' }),
    );
    expect(
      await screen.findByText(
        'Draft deleted. Published workflow versions are unchanged.',
      ),
    ).toBeInTheDocument();
    expect(
      await screen.findByText(
        'Create a draft, import a package archive, or select a saved draft to start authoring.',
      ),
    ).toBeInTheDocument();
    expect(screen.queryByRole('heading', { name: 'Text workflow' })).not.toBeInTheDocument();
    expect(deleteAttempts).toBe(2);
  });
});
