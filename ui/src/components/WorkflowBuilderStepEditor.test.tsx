import { useState } from 'react';
import { describe, expect, it, vi } from 'vitest';
import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type {
  BuilderDiagnostic,
  BuilderDraft,
} from '../api/workflowBuilderApi';
import type { WorkflowContracts } from '../lib/workflowBuilder';
import { WorkflowBuilderStepEditor } from './WorkflowBuilderStepEditor';
import {
  contracts,
  makeDraft,
  makeSecondStep,
  makeStep,
} from './step-editor/stepEditorFixtures';

interface EditorHarnessProps {
  initialDraft: BuilderDraft;
  contracts: WorkflowContracts | null;
  diagnostics: readonly BuilderDiagnostic[];
  disabled: boolean;
  stepIndex: number;
  onChangeSpy: (draft: BuilderDraft) => void;
  onMoveUp: () => void;
  onMoveDown: () => void;
  onRemove: () => void;
}

function EditorHarness({
  initialDraft,
  contracts: editorContracts,
  diagnostics,
  disabled,
  stepIndex,
  onChangeSpy,
  onMoveUp,
  onMoveDown,
  onRemove,
}: EditorHarnessProps) {
  const [draft, setDraft] = useState(initialDraft);
  return (
    <WorkflowBuilderStepEditor
      draft={draft}
      stepIndex={stepIndex}
      contracts={editorContracts}
      diagnostics={diagnostics}
      disabled={disabled}
      onChange={(next) => {
        setDraft(next);
        onChangeSpy(next);
      }}
      onMoveUp={onMoveUp}
      onMoveDown={onMoveDown}
      onRemove={onRemove}
    />
  );
}

interface RenderOptions {
  contracts?: WorkflowContracts | null;
  diagnostics?: readonly BuilderDiagnostic[];
  disabled?: boolean;
  stepIndex?: number;
}

function renderEditor(
  initialDraft: BuilderDraft,
  options: RenderOptions = {},
) {
  const latest = { draft: initialDraft };
  const onMoveUp = vi.fn();
  const onMoveDown = vi.fn();
  const onRemove = vi.fn();
  render(
    <EditorHarness
      initialDraft={initialDraft}
      contracts={options.contracts === undefined ? contracts : options.contracts}
      diagnostics={options.diagnostics ?? []}
      disabled={options.disabled ?? false}
      stepIndex={options.stepIndex ?? 0}
      onChangeSpy={(next) => {
        latest.draft = next;
      }}
      onMoveUp={onMoveUp}
      onMoveDown={onMoveDown}
      onRemove={onRemove}
    />,
  );
  return { latest, onMoveUp, onMoveDown, onRemove };
}

describe('WorkflowBuilderStepEditor', () => {
  it('renders step sections, diagnostics and condition output paths', () => {
    const draft = makeDraft({
      steps: [makeStep(), makeSecondStep()],
    });
    renderEditor(draft, {
      diagnostics: [
        {
          code: 'step.warning',
          severity: 'warning',
          message: 'Check the template.',
          stepId: 'generate',
          modelId: null,
          file: null,
        },
      ],
    });

    const article = screen.getByRole('article', { name: 'Step generate' });
    expect(
      within(article).getByRole('heading', { name: 'Step 1: generate' }),
    ).toBeInTheDocument();
    expect(article).toHaveTextContent(
      'text.generate@1.0.0 · runs at position 1',
    );
    expect(article).toHaveTextContent('Check the template.');
    expect(screen.getByLabelText(/^Step id/)).toHaveValue('generate');
    expect(screen.getByLabelText('Step type')).toHaveValue(
      'text.generate@1.0.0',
    );
    expect(screen.getByLabelText('Step description')).toHaveValue(
      'Generate the response from the brief.',
    );
    expect(article).toHaveTextContent(
      'Runtime: python. Capabilities: text-generation.',
    );

    const configuration = screen.getByRole('region', {
      name: 'Step configuration',
    });
    expect(within(configuration).getByLabelText(/^instruction/)).toHaveValue(
      'Write a clear response.',
    );
    expect(within(configuration).getByLabelText(/^template/)).toHaveValue(
      '{{instruction}}\n\nBrief:\n{{request}}',
    );
    expect(configuration).toHaveTextContent(
      'Templates insert values with double braces',
    );

    const inputs = screen.getByRole('region', { name: 'Step inputs' });
    expect(within(inputs).getByLabelText(/Input port/)).toHaveValue('request');
    expect(within(inputs).getByLabelText(/^Connect from/)).toHaveValue(
      'inputs.brief',
    );
    expect(within(inputs).getByLabelText(/^Model/)).toHaveValue(
      'models/request.yaml',
    );

    const outputs = screen.getByRole('region', { name: 'Step outputs' });
    expect(within(outputs).getByLabelText(/Output port/)).toHaveValue('text');
    expect(within(outputs).getByLabelText(/^Output model/)).toHaveValue(
      'models/response.yaml',
    );

    const dependencies = screen.getByRole('region', {
      name: 'Step dependencies',
    });
    expect(dependencies).toHaveTextContent('Runs after fetch');
    const paths = Array.from(
      dependencies.querySelectorAll('#builder-step-0-condition-paths option'),
    ).map((option) => option.getAttribute('value'));
    expect(paths).toEqual(['fetch.data', 'fetch.data.topic']);
    expect(screen.getByText('Advanced step metadata')).toBeInTheDocument();
    expect(screen.getByText('Step generate metadata')).toBeInTheDocument();
  });

  it('changes step type and reconciles ports, service binding and capabilities', async () => {
    const { latest } = renderEditor(makeDraft());
    await userEvent.selectOptions(
      screen.getByLabelText('Step type'),
      'media.render@1.0.0',
    );

    const step = latest.draft.steps[0];
    expect(step.type).toBe('media.render');
    expect(step.version).toBe('1.0.0');
    expect(step.description).toBe('Generate the response from the brief.');
    expect(step.inputs).toEqual([
      { name: 'request', model: 'models/request.yaml', from: 'inputs.brief' },
    ]);
    expect(step.outputs).toEqual([
      { name: 'media', model: 'models/media.yaml' },
    ]);
    expect(step.serviceKind).toBeNull();
    expect(step.operation).toBeNull();
    expect(latest.draft.requiredCapabilities).toEqual([
      'text-generation@1.0.0',
      'media-generation@1.0.0',
    ]);
    expect(screen.queryByLabelText(/Connection binding/)).not.toBeInTheDocument();
    const outputs = screen.getByRole('region', { name: 'Step outputs' });
    expect(within(outputs).getByLabelText(/Output port/)).toHaveValue('media');
    expect(within(outputs).getByLabelText(/^Output model/)).toHaveValue(
      'models/media.yaml',
    );
  });

  it('updates input source, adds missing ports and removes optional inputs', async () => {
    const draft = makeDraft({
      steps: [
        makeStep({
          inputs: [
            { name: 'request', model: 'models/request.yaml', from: null },
          ],
        }),
        makeSecondStep(),
      ],
    });
    const { latest } = renderEditor(draft);

    await userEvent.selectOptions(
      screen.getByLabelText(/^Connect from/),
      'fetch.data',
    );
    expect(latest.draft.steps[0].inputs[0]).toEqual({
      name: 'request',
      model: 'models/request.yaml',
      from: 'fetch.data',
    });
    expect(latest.draft.steps[0].dependsOn).toEqual(['fetch']);

    await userEvent.selectOptions(screen.getByLabelText(/^Connect from/), '');
    expect(latest.draft.steps[0].inputs[0].from).toBeNull();
    expect(latest.draft.steps[0].dependsOn).toEqual(['fetch']);

    await userEvent.selectOptions(
      screen.getByLabelText(/Input port/),
      'context',
    );
    expect(latest.draft.steps[0].inputs).toEqual([
      { name: 'context', model: 'models/response.yaml', from: null },
    ]);
    expect(
      screen.getByRole('region', { name: 'Step inputs' }),
    ).toHaveTextContent(/Required input ports are missing:\s*request\./);

    await userEvent.click(
      screen.getByRole('button', { name: 'Add required input request' }),
    );
    expect(latest.draft.steps[0].inputs).toEqual([
      { name: 'context', model: 'models/response.yaml', from: null },
      { name: 'request', model: 'models/request.yaml', from: null },
    ]);
    await userEvent.click(
      screen.getByRole('button', { name: 'Remove input context' }),
    );
    expect(latest.draft.steps[0].inputs).toEqual([
      { name: 'request', model: 'models/request.yaml', from: null },
    ]);
    await userEvent.click(
      screen.getByRole('button', { name: 'Add optional input context' }),
    );
    expect(latest.draft.steps[0].inputs).toHaveLength(2);
  });

  it('changes output ports, adds missing outputs and removes optional outputs', async () => {
    const draft = makeDraft({
      steps: [
        makeStep({
          type: 'media.render',
          version: '1.0.0',
          configuration: { prompt: 'Draw.' },
          inputs: [
            { name: 'request', model: 'models/request.yaml', from: null },
          ],
          outputs: [{ name: 'preview', model: 'models/response.yaml' }],
        }),
      ],
    });
    const { latest } = renderEditor(draft);
    expect(
      screen.getByRole('region', { name: 'Step outputs' }),
    ).toHaveTextContent(/Required output ports are missing:\s*media\./);

    await userEvent.click(
      screen.getByRole('button', { name: 'Add required output media' }),
    );
    expect(latest.draft.steps[0].outputs).toEqual([
      { name: 'preview', model: 'models/response.yaml' },
      { name: 'media', model: 'models/media.yaml' },
    ]);
    expect(
      screen.getByRole('region', { name: 'Step outputs' }),
    ).not.toHaveTextContent(/Required output ports are missing/);

    await userEvent.selectOptions(
      screen.getAllByLabelText(/Output port/)[0],
      'poster',
    );
    expect(latest.draft.steps[0].outputs[0]).toEqual({
      name: 'poster',
      model: 'models/response.yaml',
    });
    await userEvent.click(
      screen.getByRole('button', { name: 'Remove output poster' }),
    );
    expect(latest.draft.steps[0].outputs).toEqual([
      { name: 'media', model: 'models/media.yaml' },
    ]);
    await userEvent.click(
      screen.getByRole('button', { name: 'Add optional output preview' }),
    );
    expect(latest.draft.steps[0].outputs).toHaveLength(2);
    await userEvent.selectOptions(
      screen.getAllByLabelText(/^Output model/)[1],
      '',
    );
    expect(latest.draft.steps[0].outputs[1].model).toBe('');
  });

  it('edits configuration, dependencies, condition and metadata', async () => {
    const draft = makeDraft({
      steps: [
        makeStep({
          dependsOn: ['ghost'],
          configuration: {
            instruction: 'Write a clear response.',
            template: '{{instruction}}',
            format: 'text',
            legacy: 'x',
          },
        }),
        makeSecondStep(),
      ],
    });
    const { latest } = renderEditor(draft);
    expect(
      screen.getByRole('region', { name: 'Step dependencies' }),
    ).toHaveTextContent(/Unknown dependencies: ghost\./);
    await userEvent.click(
      screen.getByRole('button', { name: 'Remove dependency ghost' }),
    );
    expect(latest.draft.steps[0].dependsOn).toEqual([]);

    const configuration = screen.getByRole('region', {
      name: 'Step configuration',
    });
    expect(configuration).toHaveTextContent(
      'This step has configuration keys that the step type does not declare:',
    );
    await userEvent.click(
      within(configuration).getByRole('button', { name: 'Remove' }),
    );
    expect(latest.draft.steps[0].configuration).not.toHaveProperty('legacy');

    const instruction = within(configuration).getByLabelText(/^instruction/);
    await userEvent.clear(instruction);
    await userEvent.type(instruction, 'New instruction.');
    expect(latest.draft.steps[0].configuration.instruction).toBe(
      'New instruction.',
    );
    await userEvent.selectOptions(
      within(configuration).getByLabelText(/^format/),
      'json',
    );
    expect(latest.draft.steps[0].configuration.format).toBe('json');

    await userEvent.type(
      screen.getByLabelText(/^Condition output path/),
      'fetch.data',
    );
    await userEvent.type(screen.getByLabelText(/^Condition value/), '4');
    expect(latest.draft.steps[0].when).toBe('fetch.data >= 4');
    expect(latest.draft.steps[0].dependsOn).toEqual(['fetch']);
    expect(screen.getByText(/Current condition:/)).toBeInTheDocument();
    const requiredDependency = screen.getByLabelText(/Runs after fetch/);
    expect(requiredDependency).toBeChecked();
    expect(requiredDependency).toBeDisabled();

    await userEvent.click(
      screen.getByRole('button', { name: 'Clear condition' }),
    );
    expect(latest.draft.steps[0].when).toBeNull();
    expect(latest.draft.steps[0].dependsOn).toEqual(['fetch']);
    const dependency = screen.getByLabelText(/Runs after fetch/);
    expect(dependency).toBeChecked();
    expect(dependency).toBeEnabled();
    await userEvent.click(dependency);
    expect(latest.draft.steps[0].dependsOn).toEqual([]);

    await userEvent.click(screen.getByText('Advanced step metadata'));
    await userEvent.click(
      screen.getByRole('button', { name: 'Add step metadata entry' }),
    );
    await userEvent.type(
      screen.getByLabelText('Step generate metadata key 1'),
      'owner',
    );
    await userEvent.type(
      screen.getByLabelText('Step generate metadata value 1'),
      'team',
    );
    expect(latest.draft.steps[0].metadata).toEqual({ owner: 'team' });
  });

  it('handles move and remove controls and disabled state', async () => {
    const draft = makeDraft({ steps: [makeStep(), makeSecondStep()] });
    const { onMoveDown, onRemove } = renderEditor(draft);
    expect(
      screen.getByRole('button', { name: 'Move up step generate' }),
    ).toBeDisabled();
    const moveDown = screen.getByRole('button', {
      name: 'Move down step generate',
    });
    expect(moveDown).toBeEnabled();
    await userEvent.click(moveDown);
    expect(onMoveDown).toHaveBeenCalledTimes(1);
    await userEvent.click(
      screen.getByRole('button', { name: 'Remove step generate' }),
    );
    expect(onRemove).toHaveBeenCalledTimes(1);
  });

  it('disables all step actions when disabled', () => {
    const draft = makeDraft({ steps: [makeStep(), makeSecondStep()] });
    renderEditor(draft, { disabled: true });
    expect(
      screen.getByRole('button', { name: 'Move up step generate' }),
    ).toBeDisabled();
    expect(
      screen.getByRole('button', { name: 'Move down step generate' }),
    ).toBeDisabled();
    expect(
      screen.getByRole('button', { name: 'Remove step generate' }),
    ).toBeDisabled();
  });

  it('syncs condition fields when the step condition changes externally', async () => {
    const first = makeDraft({
      steps: [
        makeStep({ when: 'fetch.data >= 4', dependsOn: ['fetch'] }),
        makeSecondStep(),
      ],
    });
    const second = makeDraft({
      steps: [
        makeStep({ when: 'fetch.text == "ok"', dependsOn: ['fetch'] }),
        makeSecondStep(),
      ],
    });
    const props = {
      stepIndex: 0,
      contracts,
      diagnostics: [],
      onChange: vi.fn(),
      onMoveUp: vi.fn(),
      onMoveDown: vi.fn(),
      onRemove: vi.fn(),
    };
    const { rerender } = render(
      <WorkflowBuilderStepEditor draft={first} {...props} />,
    );
    expect(screen.getByRole('article')).toHaveTextContent('· conditional');
    expect(screen.getByLabelText(/^Condition output path/)).toHaveValue(
      'fetch.data',
    );
    rerender(<WorkflowBuilderStepEditor draft={second} {...props} />);
    await waitFor(() =>
      expect(screen.getByLabelText(/^Condition output path/)).toHaveValue(
        'fetch.text',
      ),
    );
    expect(screen.getByLabelText('Operator')).toHaveValue('==');
    expect(screen.getByLabelText(/^Condition value/)).toHaveValue('"ok"');
  });
});
