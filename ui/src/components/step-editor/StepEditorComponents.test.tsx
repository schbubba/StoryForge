import { describe, expect, it, vi } from 'vitest';
import { fireEvent, render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import type { WorkflowConfiguration } from '../../lib/workflowBuilder';
import { ConfigurationControl } from './ConfigurationControl';
import { StepConditionEditor } from './StepConditionEditor';
import { StepConfigurationSection } from './StepConfigurationSection';
import { StepHeader } from './StepHeader';
import { contracts, makeDraft, makeSecondStep, makeStep } from './stepEditorFixtures';

function configuration(
  overrides: Partial<WorkflowConfiguration> = {},
): WorkflowConfiguration {
  return {
    name: 'flag',
    type: 'boolean',
    required: false,
    description: 'Help text.',
    default: null,
    minimum: null,
    maximum: null,
    ...overrides,
  };
}

describe('extracted step editor components', () => {
  it('renders boolean, numeric, format, model and step-reference configuration controls', async () => {
    const draft = makeDraft({ steps: [makeStep(), makeSecondStep()] });
    const step = draft.steps[0];
    const onChange = vi.fn();
    const { rerender } = render(
      <ConfigurationControl
        definition={configuration({ name: 'stream', default: 'true' })}
        value=""
        idPrefix="p"
        draft={draft}
        step={step}
        stepIndex={0}
        disabled={false}
        onChange={onChange}
      />,
    );
    const booleanSelect = screen.getByLabelText(/^stream/);
    expect(booleanSelect).toHaveDisplayValue('Use default (true)');
    await userEvent.selectOptions(booleanSelect, 'true');
    expect(onChange).toHaveBeenLastCalledWith('true');

    rerender(
      <ConfigurationControl
        definition={configuration({
          name: 'maxTokens',
          type: 'integer',
          default: '1024',
          minimum: 256,
          maximum: 65536,
        })}
        value=""
        idPrefix="p"
        draft={draft}
        step={step}
        stepIndex={0}
        disabled={false}
        onChange={onChange}
      />,
    );
    const numberInput = screen.getByLabelText(/^maxTokens/);
    expect(numberInput).toHaveAttribute('type', 'number');
    expect(numberInput).toHaveAttribute('min', '256');
    expect(numberInput).toHaveAttribute('max', '65536');
    expect(numberInput).toHaveAttribute('placeholder', '1024');
    fireEvent.change(numberInput, { target: { value: '2048' } });
    expect(onChange).toHaveBeenLastCalledWith('2048');

    rerender(
      <ConfigurationControl
        definition={configuration({ name: 'format', type: 'string' })}
        value=""
        idPrefix="p"
        draft={draft}
        step={step}
        stepIndex={0}
        disabled={false}
        onChange={onChange}
      />,
    );
    await userEvent.selectOptions(screen.getByLabelText(/^format/), 'json');
    expect(onChange).toHaveBeenLastCalledWith('json');

    rerender(
      <ConfigurationControl
        definition={configuration({ name: 'model', type: 'string' })}
        value=""
        idPrefix="p"
        draft={draft}
        step={step}
        stepIndex={0}
        disabled={false}
        onChange={onChange}
      />,
    );
    await userEvent.selectOptions(
      screen.getByLabelText(/^model/),
      'models/request.yaml',
    );
    expect(onChange).toHaveBeenLastCalledWith('models/request.yaml');

    rerender(
      <ConfigurationControl
        definition={configuration({ name: 'retryStep', type: 'string' })}
        value=""
        idPrefix="p"
        draft={draft}
        step={step}
        stepIndex={0}
        disabled={false}
        onChange={onChange}
      />,
    );
    const retrySelect = screen.getByLabelText(/^retryStep/);
    expect(retrySelect).not.toHaveTextContent('generate');
    await userEvent.selectOptions(retrySelect, 'fetch');
    expect(onChange).toHaveBeenLastCalledWith('fetch');
  });

  it('renders long text, array, object and plain string controls', async () => {
    const draft = makeDraft();
    const step = draft.steps[0];
    const onChange = vi.fn();
    const base = {
      value: '',
      idPrefix: 'p',
      draft,
      step,
      stepIndex: 0,
      disabled: false,
      onChange,
    };
    const { rerender } = render(
      <ConfigurationControl
        {...base}
        definition={configuration({ name: 'template', type: 'string' })}
      />,
    );
    const template = screen.getByLabelText(/^template/);
    expect(template.tagName).toBe('TEXTAREA');
    expect(template).toHaveAttribute('rows', '5');

    rerender(
      <ConfigurationControl
        {...base}
        definition={configuration({ name: 'items', type: 'array' })}
      />,
    );
    const arrayInput = screen.getByLabelText(/^items/);
    expect(arrayInput).toHaveAttribute('placeholder', 'JSON value');

    rerender(
      <ConfigurationControl
        {...base}
        definition={configuration({ name: 'plain', type: 'string' })}
      />,
    );
    const plain = screen.getByLabelText(/^plain/);
    expect(plain.tagName).toBe('INPUT');
    fireEvent.change(plain, { target: { value: 'hello' } });
    expect(onChange).toHaveBeenLastCalledWith('hello');
  });

  it('shows configuration help, empty state and unknown key removal', async () => {
    const draft = makeDraft({
      steps: [makeStep({ configuration: { instruction: 'Write.', legacy: 'x' } })],
    });
    const onUpdateConfig = vi.fn();
    const textGenerate = contracts.stepTypes.find(
      (type) => type.id === 'text.generate',
    )!;
    const { rerender } = render(
      <StepConfigurationSection
        draft={draft}
        step={draft.steps[0]}
        stepIndex={0}
        type={textGenerate}
        prefix="p"
        disabled={false}
        onUpdateConfig={onUpdateConfig}
      />,
    );
    expect(screen.getByText(/Templates insert values with double braces/)).toBeInTheDocument();
    expect(screen.getByText(/This step has configuration keys/)).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Remove' }));
    expect(onUpdateConfig).toHaveBeenCalledWith('legacy', '');

    rerender(
      <StepConfigurationSection
        draft={draft}
        step={draft.steps[0]}
        stepIndex={0}
        type={{ ...textGenerate, configuration: [] }}
        prefix="p"
        disabled={false}
        onUpdateConfig={onUpdateConfig}
      />,
    );
    expect(
      screen.getByText('This step type has no configuration.'),
    ).toBeInTheDocument();
  });

  it('edits condition fields, shows warnings and clears the condition', async () => {
    const onChangeCondition = vi.fn();
    const step = makeStep({ when: 'fetch.data >= 4', dependsOn: ['fetch'] });
    const { rerender } = render(
      <StepConditionEditor
        step={step}
        prefix="p"
        disabled={false}
        conditionPath="fetch.data"
        conditionOperator=">="
        conditionValue="4"
        conditionPaths={['fetch.data']}
        onChangeCondition={onChangeCondition}
      />,
    );
    expect(screen.getByText('Waits for: fetch.')).toBeInTheDocument();
    expect(screen.getByText(/Current condition:/)).toBeInTheDocument();
    expect(screen.getByLabelText(/^Condition output path/)).toHaveValue(
      'fetch.data',
    );
    const value = screen.getByLabelText(/^Condition value/);
    fireEvent.change(value, { target: { value: '5' } });
    expect(onChangeCondition).toHaveBeenLastCalledWith('fetch.data', '>=', '5');
    await userEvent.click(
      screen.getByRole('button', { name: 'Clear condition' }),
    );
    expect(onChangeCondition).toHaveBeenLastCalledWith('', '>=', '');

    rerender(
      <StepConditionEditor
        step={step}
        prefix="p"
        disabled={true}
        conditionPath="fetch.data"
        conditionOperator=">="
        conditionValue=""
        conditionPaths={['fetch.data']}
        onChangeCondition={onChangeCondition}
      />,
    );
    expect(
      screen.getByText(/incomplete condition is not saved/),
    ).toBeInTheDocument();
    expect(screen.getByLabelText(/^Condition value/)).toBeDisabled();

    rerender(
      <StepConditionEditor
        step={step}
        prefix="p"
        disabled={false}
        conditionPath=""
        conditionOperator=">="
        conditionValue=""
        conditionPaths={[]}
        onChangeCondition={onChangeCondition}
      />,
    );
    expect(
      screen.queryByRole('button', { name: 'Clear condition' }),
    ).not.toBeInTheDocument();
  });

  it('renders header fallback labels and cycle status', () => {
    render(
      <StepHeader
        step={makeStep({ id: '' })}
        stepIndex={0}
        stepCount={1}
        position={null}
        disabled={false}
        onMoveUp={vi.fn()}
        onMoveDown={vi.fn()}
        onRemove={vi.fn()}
      />,
    );
    expect(screen.getByRole('heading', { name: 'Step 1: (no id)' })).toBeInTheDocument();
    expect(screen.getByText(/part of a dependency cycle/)).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: 'Move up step 1' }),
    ).toBeDisabled();
    expect(
      screen.getByRole('button', { name: 'Move down step 1' }),
    ).toBeDisabled();
    expect(
      screen.getByRole('button', { name: 'Remove step 1' }),
    ).toBeEnabled();
  });
});
