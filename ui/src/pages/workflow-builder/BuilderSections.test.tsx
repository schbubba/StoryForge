import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import type { WorkflowSummary } from '../../api/client';
import type {
  BuilderDiagnostic,
  BuilderDraft,
} from '../../api/workflowBuilderApi';
import { executionOrder, type WorkflowContracts } from '../../lib/workflowBuilder';
import { BuilderCapabilitiesCard } from './BuilderCapabilitiesCard';
import { BuilderDraftTestSection } from './BuilderDraftTestSection';
import { BuilderInputsSection } from './BuilderInputsSection';
import { BuilderOverview } from './BuilderOverview';
import { BuilderProfileCard } from './BuilderProfileCard';
import { BuilderPublishedVersions } from './BuilderPublishedVersions';
import { BuilderPublishLifecycle } from './BuilderPublishLifecycle';
import { BuilderSidebar } from './BuilderSidebar';
import { BuilderStructurePreview } from './BuilderStructurePreview';

function baseDraft(overrides: Partial<BuilderDraft> = {}): BuilderDraft {
  return {
    draftId: 'draft-1',
    schema: 'storyforge.workflow/v2',
    id: 'text-workflow',
    name: 'Text workflow',
    version: '1.0.0',
    description: 'Demo draft',
    category: null,
    subcategory: null,
    metadata: {},
    requiredCapabilities: [],
    inputs: [],
    outputs: [],
    models: [],
    steps: [],
    createdAt: '2026-12-19T00:00:00Z',
    updatedAt: '2026-12-19T00:00:00Z',
    publishedVersions: [],
    ...overrides,
  } as BuilderDraft;
}

function step(id: string) {
  return {
    id,
    type: 'text.generate',
    version: '1.0.0',
    description: 'Generate text',
    metadata: {},
    configuration: {},
    inputs: [],
    outputs: [{ name: 'text', model: 'models/response.yaml' }],
    dependsOn: [],
    when: null,
  };
}

const summary = {
  id: 'text-workflow',
  name: 'Text workflow',
  version: '1.0.0',
  description: 'Generates a text response.',
  category: 'general',
  subcategory: null,
  path: 'text-workflow-v1.0.0',
  metadata: {},
  scope: 'organization',
} as unknown as WorkflowSummary;

const templates = [
  {
    id: 'blank',
    name: 'Blank workflow',
    description: 'Start with no models.',
  },
  {
    id: 'text-generation',
    name: 'Text generation starter',
    description: 'One input and one step.',
  },
];

function renderWithRouter(ui: React.ReactElement) {
  return render(<MemoryRouter>{ui}</MemoryRouter>);
}

describe('workflow builder sections', () => {
  it('wires sidebar template changes and draft creation', async () => {
    const setTemplateId = vi.fn();
    const createDraft = vi.fn(() => Promise.resolve());
    render(
      <BuilderSidebar
        canWrite
        busy={false}
        disabled={false}
        pending={null}
        templates={templates}
        templateId="blank"
        setTemplateId={setTemplateId}
        copyKey=""
        setCopyKey={vi.fn()}
        packages={[summary]}
        selectedTemplate={templates[0]}
        createDraft={createDraft}
        importInputRef={{ current: null }}
        importFile={null}
        setImportFile={vi.fn()}
        importDraft={vi.fn(() => Promise.resolve())}
        drafts={[]}
        draft={null}
        openDraft={vi.fn(() => Promise.resolve())}
        reloadDrafts={vi.fn(() => Promise.resolve())}
      />,
    );

    await userEvent.selectOptions(
      screen.getByLabelText(/Starter template/),
      'text-generation',
    );
    expect(setTemplateId).toHaveBeenCalledWith('text-generation');
    await userEvent.click(screen.getByRole('button', { name: 'Create draft' }));
    expect(createDraft).toHaveBeenCalled();
    expect(screen.getByText('No saved drafts yet.')).toBeInTheDocument();
    expect(
      screen.getByText(/Supported files inside the archive are YAML, Markdown, JSON and/),
    ).toBeInTheDocument();
  });

  it('renders overview actions and validation diagnostics', async () => {
    const diagnostic: BuilderDiagnostic = {
      code: 'step.config-missing',
      severity: 'error',
      message: "Step 'generate' needs configuration 'instruction'.",
      stepId: 'generate',
      modelId: null,
      file: 'workflow.yaml',
    };
    const validateDraft = vi.fn(() => Promise.resolve());
    const publishDraft = vi.fn(() => Promise.resolve());
    const exportDraft = vi.fn(() => Promise.resolve());
    const setConfirmDelete = vi.fn();
    render(
      <BuilderOverview
        draft={baseDraft({ publishedVersions: ['1.0.0'] })}
        validation={{ valid: false, diagnostics: [diagnostic] }}
        diagnostics={[diagnostic]}
        topDiagnostics={[diagnostic]}
        pending={null}
        busy={false}
        disabled={false}
        canWrite
        hasUnsavedChanges
        saveDraft={vi.fn(() => Promise.resolve())}
        validateDraft={validateDraft}
        publishDraft={publishDraft}
        exportDraft={exportDraft}
        setConfirmDelete={setConfirmDelete}
      />,
    );

    expect(screen.getByRole('heading', { name: 'Text workflow' })).toBeInTheDocument();
    expect(
      screen.getByText(/Unsaved changes\. Select Save draft to keep them/),
    ).toBeInTheDocument();
    expect(
      screen.getAllByText(/Step 'generate' needs configuration 'instruction'\./)
        .length,
    ).toBeGreaterThanOrEqual(1);
    await userEvent.click(screen.getByRole('button', { name: 'Validate' }));
    expect(validateDraft).toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: 'Publish version' }));
    expect(publishDraft).toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: 'Export zip' }));
    expect(exportDraft).toHaveBeenCalled();
    await userEvent.click(screen.getByRole('button', { name: 'Delete draft' }));
    expect(setConfirmDelete).toHaveBeenCalledWith(true);
  });

  it('adds, renames and removes inputs through the section callbacks', async () => {
    const applyDraft = vi.fn();
    const draft = baseDraft({
      models: [
        {
          id: 'request',
          name: 'Request',
          version: '1.0.0',
          kind: 'object',
          description: '',
          path: 'models/request.yaml',
          fields: [],
        },
      ],
      inputs: [
        {
          name: 'brief',
          model: 'models/request.yaml',
          required: true,
          description: 'Brief text',
        },
      ],
    });
    render(
      <BuilderInputsSection
        draft={draft}
        disabled={false}
        applyDraft={applyDraft}
      />,
    );

    fireEvent.change(screen.getByLabelText('Input name'), {
      target: { value: 'prompt' },
    });
    let next = applyDraft.mock.calls[0][0] as BuilderDraft;
    expect(next.inputs[0].name).toBe('prompt');

    applyDraft.mockClear();
    await userEvent.click(screen.getByRole('button', { name: 'Add input' }));
    next = applyDraft.mock.calls[0][0] as BuilderDraft;
    expect(next.inputs).toHaveLength(2);

    applyDraft.mockClear();
    await userEvent.click(
      screen.getByRole('button', { name: 'Remove input brief' }),
    );
    next = applyDraft.mock.calls[0][0] as BuilderDraft;
    expect(next.inputs).toEqual([]);
  });

  it('removes unknown capabilities and toggles known capabilities', async () => {
    const applyDraft = vi.fn();
    const contracts = {
      stepTypes: [],
      capabilities: [
        {
          id: 'text-generation',
          version: '1.0.0',
          description: 'Text generation.',
        },
      ],
    } as unknown as WorkflowContracts;
    render(
      <BuilderCapabilitiesCard
        draft={baseDraft({ requiredCapabilities: ['custom@1.0.0'] })}
        contracts={contracts}
        disabled={false}
        applyDraft={applyDraft}
        hasUnknownCapability
      />,
    );

    expect(screen.getByText('custom@1.0.0')).toBeInTheDocument();
    await userEvent.click(
      screen.getByRole('checkbox', { name: /text-generation@1\.0\.0/ }),
    );
    let next = applyDraft.mock.calls[0][0] as BuilderDraft;
    expect(next.requiredCapabilities).toEqual([
      'custom@1.0.0',
      'text-generation@1.0.0',
    ]);

    applyDraft.mockClear();
    await userEvent.click(screen.getByRole('button', { name: 'Remove' }));
    next = applyDraft.mock.calls[0][0] as BuilderDraft;
    expect(next.requiredCapabilities).toEqual([]);
  });

  it('shows execution order and final output preview', () => {
    const draft = baseDraft({
      outputs: [
        { name: 'result', model: 'models/response.yaml', from: 'generate.text' },
      ],
      steps: [step('generate')],
    });
    render(
      <BuilderStructurePreview
        draft={draft}
        order={executionOrder(draft.steps)}
      />,
    );

    expect(screen.getByText('1. generate')).toBeInTheDocument();
    expect(screen.getByText('No dependencies.')).toBeInTheDocument();
    expect(screen.getByText('result')).toBeInTheDocument();
    expect(screen.getByText('generate.text')).toBeInTheDocument();
    expect(screen.getByText('models/response.yaml')).toBeInTheDocument();
  });

  it('wires published version actions and scope labels', async () => {
    const loadVersions = vi.fn(() => Promise.resolve());
    const viewVersion = vi.fn(() => Promise.resolve());
    const exportVersion = vi.fn(() => Promise.resolve());
    renderWithRouter(
      <BuilderPublishedVersions
        draft={baseDraft()}
        versions={[summary]}
        versionsLoading={false}
        versionError={null}
        versionDetail={null}
        versionBusy={null}
        loadVersions={loadVersions}
        viewVersion={viewVersion}
        exportVersion={exportVersion}
      />,
    );

    const section = screen.getByRole('region', { name: 'Published versions' });
    expect(within(section).getByText('Organization')).toBeInTheDocument();
    await userEvent.click(
      within(section).getByRole('button', { name: 'View version' }),
    );
    expect(viewVersion).toHaveBeenCalledWith(summary);
    await userEvent.click(
      within(section).getByRole('button', { name: 'Export version' }),
    );
    expect(exportVersion).toHaveBeenCalledWith(summary);
    await userEvent.click(
      within(section).getByRole('button', { name: 'Refresh versions' }),
    );
    expect(loadVersions).toHaveBeenCalledWith('text-workflow');
  });

  it('renders draft test run inputs, permissions and actions', async () => {
    const startDraftTest = vi.fn(() => Promise.resolve());
    const draft = baseDraft({
      inputs: [
        {
          name: 'brief',
          model: 'models/request.yaml',
          required: true,
          description: 'The brief',
        },
      ],
    });
    renderWithRouter(
      <BuilderDraftTestSection
        draft={draft}
        canRun
        busy={false}
        pending={null}
        projectId="project_1"
        setProjectId={vi.fn()}
        projects={[
          {
            projectId: 'project_1',
            name: 'First project',
            description: null,
            status: 'active',
            runCount: 0,
            createdAt: '2026-12-19T00:00:00Z',
            updatedAt: '2026-12-19T00:00:00Z',
          },
        ]}
        testInputs={{ brief: '' }}
        setTestInputs={vi.fn()}
        testErrors={{ brief: 'Input "brief" is required.' }}
        setTestErrors={vi.fn()}
        testRun={{ runId: 'run_test', status: 'queued' }}
        startDraftTest={startDraftTest}
      />,
    );

    expect(screen.getByText('Input "brief" is required.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Open test run' })).toHaveAttribute(
      'href',
      '/runs/run_test',
    );
    await userEvent.click(
      screen.getByRole('button', { name: 'Start draft test run' }),
    );
    expect(startDraftTest).toHaveBeenCalled();
  });

  it('asks for a project before a draft test run can start', () => {
    renderWithRouter(
      <BuilderDraftTestSection
        draft={baseDraft()}
        canRun
        busy={false}
        pending={null}
        projectId=""
        setProjectId={vi.fn()}
        projects={[
          {
            projectId: 'project_1',
            name: 'First project',
            description: null,
            status: 'active',
            runCount: 0,
            createdAt: '2026-12-19T00:00:00Z',
            updatedAt: '2026-12-19T00:00:00Z',
          },
        ]}
        testInputs={{}}
        setTestInputs={vi.fn()}
        testErrors={{}}
        setTestErrors={vi.fn()}
        testRun={null}
        startDraftTest={vi.fn(() => Promise.resolve())}
      />,
    );

    expect(
      screen.getByText('Select an active project to start a draft test run.'),
    ).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Start draft test run' }),
    ).toBeDisabled();
  });

  it('warns when schema v1 still contains workflow inputs or outputs', () => {
    render(
      <BuilderProfileCard
        draft={baseDraft({
          schema: 'storyforge.workflow/v1',
          inputs: [
            {
              name: 'brief',
              model: 'models/request.yaml',
              required: true,
              description: '',
            },
          ],
        })}
        disabled={false}
        applyDraft={vi.fn()}
      />,
    );

    expect(
      screen.getByText(
        /Schema v1 does not allow workflow inputs or final outputs\./,
      ),
    ).toBeInTheDocument();
  });

  it('allows models in schema v1 without a warning', () => {
    render(
      <BuilderProfileCard
        draft={baseDraft({
          schema: 'storyforge.workflow/v1',
          models: [
            {
              id: 'request',
              name: 'Request',
              version: '1.0.0',
              kind: 'object',
              description: '',
              path: 'models/request.yaml',
              fields: [],
            },
          ],
        })}
        disabled={false}
        applyDraft={vi.fn()}
      />,
    );

    expect(
      screen.queryByText(/Schema v1 does not allow/),
    ).not.toBeInTheDocument();
  });

  it('warns when published versions belong to a previous workflow id', () => {
    renderWithRouter(
      <BuilderPublishedVersions
        draft={baseDraft({ id: 'renamed-workflow' })}
        versions={[summary]}
        versionsId="text-workflow"
        versionsLoading={false}
        versionError={null}
        versionDetail={null}
        versionBusy={null}
        loadVersions={vi.fn(() => Promise.resolve())}
        viewVersion={vi.fn(() => Promise.resolve())}
        exportVersion={vi.fn(() => Promise.resolve())}
      />,
    );

    expect(screen.getByRole('status')).toHaveTextContent(
      'Published versions below are for text-workflow. Select Refresh versions to load versions for renamed-workflow.',
    );
  });

  it('describes the publish lifecycle without duplicating action buttons', () => {
    render(<BuilderPublishLifecycle canWrite />);

    expect(screen.getByText(/Save edits as a draft\./)).toBeInTheDocument();
    expect(
      screen.getByText(/Use the Save draft, Validate and Publish version actions/),
    ).toBeInTheDocument();
    expect(screen.queryByRole('button')).not.toBeInTheDocument();
  });

  it('explains why a read-only session cannot save or publish', () => {
    render(<BuilderPublishLifecycle canWrite={false} />);

    expect(
      screen.getByText(/This session is read-only, so it can validate and export/),
    ).toBeInTheDocument();
  });
});
