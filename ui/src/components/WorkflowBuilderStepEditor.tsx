import { useEffect, useRef, useState } from 'react';
import type {
  BuilderDraft,
  BuilderDiagnostic,
} from '../api/workflowBuilderApi';
import {
  capabilityDeclarations,
  conditionSourceStep,
  connectionOptions,
  diagnosticsForStep,
  executionOrder,
  findModel,
  findStepType,
  impliedDependencies,
  kindForModelPath,
  modelForKind,
  stepTypeKey,
  withCapabilities,
  wouldCreateDependencyCycle,
  type WorkflowConfiguration,
  type WorkflowContracts,
  type WorkflowPort,
  type WorkflowStep,
} from '../lib/workflowBuilder';
import {
  BuilderDiagnostics,
  KeyValueEditor,
} from './WorkflowBuilderControls';

function parseCondition(when: string | null | undefined): {
  path: string;
  operator: string;
  value: string;
} {
  if (!when?.trim()) {
    return { path: '', operator: '>=', value: '' };
  }
  const match = /^(.*?)\s*(<=|>=|==|!=|<|>|contains)\s*(.+)$/.exec(
    when.trim(),
  );
  if (!match) {
    return { path: when.trim(), operator: '>=', value: '' };
  }
  return { path: match[1].trim(), operator: match[2], value: match[3].trim() };
}

function conditionPathOptions(
  draft: BuilderDraft,
  currentStepId: string,
): string[] {
  const paths = new Set<string>();
  for (const step of draft.steps) {
    if (step.id === currentStepId) {
      continue;
    }
    for (const output of step.outputs) {
      const base = `${step.id}.${output.name}`;
      paths.add(base);
      const model = findModel(draft.models, output.model);
      if (model?.kind === 'object') {
        for (const field of model.fields) {
          paths.add(`${base}.${field.name}`);
        }
      }
    }
  }
  return [...paths];
}

function portFor(
  ports: readonly WorkflowPort[] | undefined,
  name: string,
): WorkflowPort | undefined {
  return ports?.find((port) => port.name === name);
}

function renameStepInDraft(
  draft: BuilderDraft,
  oldId: string,
  newId: string,
): BuilderDraft {
  if (!oldId || !newId || oldId === newId) {
    return draft;
  }
  return {
    ...draft,
    outputs: draft.outputs.map((output) =>
      output.from === oldId || output.from.startsWith(`${oldId}.`)
        ? { ...output, from: `${newId}${output.from.slice(oldId.length)}` }
        : output,
    ),
    steps: draft.steps.map((step) => ({
      ...step,
      dependsOn: step.dependsOn.map((dependency) =>
        dependency === oldId ? newId : dependency,
      ),
      inputs: step.inputs.map((input) =>
        input.from &&
        (input.from === oldId || input.from.startsWith(`${oldId}.`))
          ? {
              ...input,
              from: `${newId}${input.from.slice(oldId.length)}`,
            }
          : input,
      ),
      when:
        step.when &&
        (step.when.startsWith(`${oldId}.`) || step.when === oldId)
          ? `${newId}${step.when.slice(oldId.length)}`
          : step.when,
    })),
  };
}

interface WorkflowBuilderStepEditorProps {
  draft: BuilderDraft;
  stepIndex: number;
  contracts: WorkflowContracts | null;
  diagnostics: readonly BuilderDiagnostic[];
  disabled?: boolean;
  onChange: (draft: BuilderDraft) => void;
  onMoveUp: () => void;
  onMoveDown: () => void;
  onRemove: () => void;
}

export function WorkflowBuilderStepEditor({
  draft,
  stepIndex,
  contracts,
  diagnostics,
  disabled = false,
  onChange,
  onMoveUp,
  onMoveDown,
  onRemove,
}: WorkflowBuilderStepEditorProps) {
  const step = draft.steps[stepIndex];
  const type = findStepType(contracts, step.type, step.version);
  const prefix = `builder-step-${stepIndex}`;
  const stepDiagnostics = diagnosticsForStep(diagnostics, step.id);
  const inputs = type?.inputs ?? [];
  const outputs = type?.outputs ?? [];
  const allStepTypes = contracts?.stepTypes ?? [];
  const executions = executionOrder(draft.steps);
  const waitFor = step.dependsOn;
  const implied = impliedDependencies(step);
  const conditionPaths = conditionPathOptions(draft, step.id);

  const [conditionPath, setConditionPath] = useState(
    () => parseCondition(step.when).path,
  );
  const [conditionOperator, setConditionOperator] = useState(
    () => parseCondition(step.when).operator,
  );
  const [conditionValue, setConditionValue] = useState(
    () => parseCondition(step.when).value,
  );
  const lastConditionWhen = useRef<string | null | undefined>(step.when);

  useEffect(() => {
    if (step.when === lastConditionWhen.current) {
      return;
    }
    lastConditionWhen.current = step.when;
    const parsed = parseCondition(step.when);
    setConditionPath(parsed.path);
    setConditionOperator(parsed.operator);
    setConditionValue(parsed.value);
  }, [step.when]);

  const updateStep = (patch: Partial<WorkflowStep>) => {
    onChange({
      ...draft,
      steps: draft.steps.map((item, index) =>
        index === stepIndex ? { ...item, ...patch } : item,
      ),
    });
  };

  const changeStepId = (value: string) => {
    const oldId = step.id;
    const nextDraft = renameStepInDraft(draft, oldId, value);
    onChange({
      ...nextDraft,
      steps: nextDraft.steps.map((item, index) =>
        index === stepIndex ? { ...item, id: value } : item,
      ),
    });
  };

  const changeType = (key: string) => {
    const separator = key.lastIndexOf('@');
    if (separator <= 0) {
      return;
    }
    const typeId = key.slice(0, separator);
    const version = key.slice(separator + 1);
    const nextType = findStepType(contracts, typeId, version);
    if (!nextType) {
      return;
    }

    const nextInputs = nextType.inputs
      .filter(
        (port) =>
          port.required ||
          step.inputs.some((input) => input.name === port.name),
      )
      .map((port) => {
        const existing = step.inputs.find((input) => input.name === port.name);
        if (existing) {
          const model = findModel(draft.models, existing.model);
          return model && model.kind === port.kind
            ? existing
            : {
                ...existing,
                model: modelForKind(draft.models, port.kind),
              };
        }
        return {
          name: port.name,
          model: modelForKind(draft.models, port.kind),
          from: null,
        };
      });

    const nextOutputs = nextType.outputs
      .filter(
        (port) =>
          port.required ||
          step.outputs.some((output) => output.name === port.name),
      )
      .map((port) => {
        const existing = step.outputs.find(
          (output) => output.name === port.name,
        );
        if (existing) {
          const model = findModel(draft.models, existing.model);
          return model && model.kind === port.kind
            ? existing
            : { ...existing, model: modelForKind(draft.models, port.kind) };
        }
        return {
          name: port.name,
          model: modelForKind(draft.models, port.kind),
        };
      });

    const hasService = Boolean(nextType.serviceKindPrefix);
    const nextServiceKind = hasService ? step.serviceKind ?? null : null;
    const nextOperation =
      hasService && nextServiceKind?.trim()
        ? nextType.operation ?? null
        : hasService
          ? step.operation && step.serviceKind ? nextType.operation ?? null : null
          : null;

    onChange({
      ...draft,
      requiredCapabilities: withCapabilities(
        draft.requiredCapabilities,
        capabilityDeclarations(nextType, contracts),
      ),
      steps: draft.steps.map((item, index) =>
        index === stepIndex
          ? {
              ...item,
              type: nextType.id,
              version: nextType.version,
              description: item.description || nextType.purpose,
              inputs: nextInputs,
              outputs: nextOutputs,
              serviceKind: nextServiceKind,
              operation: nextServiceKind ? nextOperation : null,
            }
          : item,
      ),
    });
  };

  const updateConfig = (name: string, value: string) => {
    const next = { ...(step.configuration ?? {}) };
    if (value === '') {
      delete next[name];
    } else {
      next[name] = value;
    }
    updateStep({ configuration: next });
  };

  const updateInput = (
    inputIndex: number,
    patch: Partial<WorkflowStep['inputs'][number]>,
  ) => {
    updateStep({
      inputs: step.inputs.map((input, index) =>
        index === inputIndex ? { ...input, ...patch } : input,
      ),
    });
  };

  const changeInputPort = (inputIndex: number, name: string) => {
    const input = step.inputs[inputIndex];
    const nextPort = portFor(inputs, name);
    const sourceKind =
      input.from && !input.from.startsWith('inputs.')
        ? (() => {
            const sourceStepId = input.from!.split('.')[0];
            const sourceOutputName = input.from!.split('.')[1];
            const sourceStep = draft.steps.find(
              (item) => item.id === sourceStepId,
            );
            const sourceOutput = sourceStep?.outputs.find(
              (item) => item.name === sourceOutputName,
            );
            return kindForModelPath(draft.models, sourceOutput?.model);
          })()
        : null;
    const modelKind = kindForModelPath(draft.models, input.model);
    const keepConnection =
      !nextPort || !input.from || sourceKind === nextPort.kind;
    const keepModel = !nextPort || modelKind === nextPort.kind;
    updateInput(inputIndex, {
      name,
      model: keepModel
        ? input.model
        : modelForKind(draft.models, nextPort!.kind),
      from: keepConnection ? input.from : null,
    });
  };

  const changeInputSource = (inputIndex: number, value: string) => {
    const input = step.inputs[inputIndex];
    const port = portFor(inputs, input.name);
    if (!value) {
      updateInput(inputIndex, { from: null });
      return;
    }
    const options = connectionOptions(
      draft,
      step.id,
      port?.kind ?? 'text',
    );
    const fromInput = options.inputs.find((option) => option.value === value);
    const fromStep = options.stepOutputs.find(
      (option) => option.value === value,
    );
    const connection = fromInput ?? fromStep;
    if (!connection) {
      updateInput(inputIndex, { from: value });
      return;
    }
    let nextDependencies = [...step.dependsOn];
    if (fromStep) {
      const sourceStepId = value.split('.')[0];
      if (
        sourceStepId &&
        sourceStepId !== step.id &&
        !nextDependencies.includes(sourceStepId) &&
        !wouldCreateDependencyCycle(draft.steps, step.id, sourceStepId)
      ) {
        nextDependencies = [...nextDependencies, sourceStepId];
      }
    }
    updateStep({
      dependsOn: nextDependencies,
      inputs: step.inputs.map((item, index) =>
        index === inputIndex
          ? { ...item, from: value, model: connection.model }
          : item,
      ),
    });
  };

  const changeOutputPort = (outputIndex: number, name: string) => {
    const output = step.outputs[outputIndex];
    const nextPort = portFor(outputs, name);
    const modelKind = kindForModelPath(draft.models, output.model);
    const keepModel = !nextPort || modelKind === nextPort.kind;
    updateStep({
      outputs: step.outputs.map((item, index) =>
        index === outputIndex
          ? {
              ...item,
              name,
              model: keepModel
                ? item.model
                : modelForKind(draft.models, nextPort!.kind),
            }
          : item,
      ),
    });
  };

  const addInputPort = (port: WorkflowPort) => {
    updateStep({
      inputs: [
        ...step.inputs,
        {
          name: port.name,
          model: modelForKind(draft.models, port.kind),
          from: null,
        },
      ],
    });
  };

  const addOutputPort = (port: WorkflowPort) => {
    updateStep({
      outputs: [
        ...step.outputs,
        {
          name: port.name,
          model: modelForKind(draft.models, port.kind),
        },
      ],
    });
  };

  const missingRequiredInputs = inputs.filter(
    (port) =>
      port.required && !step.inputs.some((input) => input.name === port.name),
  );
  const missingRequiredOutputs = outputs.filter(
    (port) =>
      port.required && !step.outputs.some((output) => output.name === port.name),
  );
  const missingOptionalInputs = inputs.filter(
    (port) =>
      !port.required && !step.inputs.some((input) => input.name === port.name),
  );
  const missingOptionalOutputs = outputs.filter(
    (port) =>
      !port.required && !step.outputs.some((output) => output.name === port.name),
  );
  const unknownConfigKeys = Object.keys(step.configuration ?? {}).filter(
    (key) => !type?.configuration.some((definition) => definition.name === key),
  );
  const missingDependencies = step.dependsOn.filter(
    (dependency) => !draft.steps.some((item) => item.id === dependency),
  );

  const setCondition = (
    path: string,
    operator: string,
    value: string,
  ) => {
    setConditionPath(path);
    setConditionOperator(operator);
    setConditionValue(value);
    const nextWhen =
      path.trim() && value.trim()
        ? `${path.trim()} ${operator} ${value.trim()}`
        : null;
    lastConditionWhen.current = nextWhen;
    let nextDependencies = [...step.dependsOn];
    const source = conditionSourceStep(nextWhen);
    if (
      source &&
      source !== step.id &&
      draft.steps.some((item) => item.id === source) &&
      !nextDependencies.includes(source) &&
      !wouldCreateDependencyCycle(draft.steps, step.id, source)
    ) {
      nextDependencies = [...nextDependencies, source];
    }
    updateStep({ when: nextWhen, dependsOn: nextDependencies });
  };

  const modelOptionsForKind = (kind: string | null): string[] => {
    const models = draft.models.filter(
      (model) => !kind || model.kind === kind,
    );
    return models.map((model) => model.path);
  };

  return (
    <article className="builder-card builder-step" aria-label={`Step ${step.id || stepIndex + 1}`}>
      <div className="builder-card-head">
        <div>
          <h4>
            Step {stepIndex + 1}: {step.id || '(no id)'}
          </h4>
          <p className="muted small">
            {step.type}@{step.version}
            {executions.items.find((item) => item.step === step)?.position
              ? ` · runs at position ${executions.items.find((item) => item.step === step)?.position}`
              : ' · part of a dependency cycle'}
            {step.when ? ' · conditional' : ''}
          </p>
        </div>
        <div className="actions">
          <button
            type="button"
            disabled={disabled || stepIndex === 0}
            onClick={onMoveUp}
            aria-label={`Move step ${step.id || stepIndex + 1} up`}
          >
            Move up
          </button>
          <button
            type="button"
            disabled={disabled || stepIndex === draft.steps.length - 1}
            onClick={onMoveDown}
            aria-label={`Move step ${step.id || stepIndex + 1} down`}
          >
            Move down
          </button>
          <button
            type="button"
            className="danger"
            disabled={disabled}
            onClick={onRemove}
            aria-label={`Remove step ${step.id || stepIndex + 1}`}
          >
            Remove step
          </button>
        </div>
      </div>
      <BuilderDiagnostics diagnostics={stepDiagnostics} />

      <div className="builder-grid">
        <label className="field" htmlFor={`${prefix}-id`}>
          <span>Step id</span>
          <input
            id={`${prefix}-id`}
            disabled={disabled}
            value={step.id}
            onChange={(event) => changeStepId(event.target.value)}
          />
          <span className="muted small">
            Unique slug. Inputs, conditions and outputs refer to steps by this
            id.
          </span>
        </label>
        <label className="field" htmlFor={`${prefix}-type`}>
          <span>Step type</span>
          <select
            id={`${prefix}-type`}
            disabled={disabled}
            value={stepTypeKey(step)}
            onChange={(event) => changeType(event.target.value)}
          >
            {allStepTypes.map((candidate) => (
              <option
                key={stepTypeKey(candidate)}
                value={stepTypeKey(candidate)}
              >
                {candidate.id}@{candidate.version} — {candidate.purpose}
              </option>
            ))}
            {!type && (
              <option value={stepTypeKey(step)}>
                {step.type}@{step.version} (unknown step type)
              </option>
            )}
          </select>
        </label>
        <label className="field" htmlFor={`${prefix}-description`}>
          <span>Step description</span>
          <textarea
            id={`${prefix}-description`}
            rows={2}
            disabled={disabled}
            value={step.description}
            onChange={(event) =>
              updateStep({ description: event.target.value })
            }
          />
        </label>
      </div>

      {type && (
        <div className="builder-help">
          <p>
            <strong>{type.purpose}.</strong> {type.description}
          </p>
          <p className="muted small">
            Runtime: {type.execution.runtime}. Capabilities:{' '}
            {type.execution.capabilities.join(', ') || 'none'}.
          </p>
          {type.validation.length > 0 && (
            <ul className="builder-help-list">
              {type.validation.map((requirement) => (
                <li key={requirement.id}>{requirement.description}</li>
              ))}
            </ul>
          )}
          {type.serviceKindPrefix && (
            <label className="field" htmlFor={`${prefix}-service-kind`}>
              <span>Connection binding (optional)</span>
              <input
                id={`${prefix}-service-kind`}
                disabled={disabled}
                placeholder={`${type.serviceKindPrefix}:<integration-id>`}
                value={step.serviceKind ?? ''}
                onChange={(event) => {
                  const value = event.target.value;
                  updateStep({
                    serviceKind: value.trim() ? value : null,
                    operation: value.trim() ? type.operation ?? null : null,
                  });
                }}
              />
              <span className="muted small">
                Leave blank to use host provider settings. When set, operation
                is {type.operation ?? 'fixed by the contract'}. Credentials are
                stored in Connections, never in this workflow.
              </span>
            </label>
          )}
          {!type.serviceKindPrefix &&
            (step.serviceKind || step.operation) && (
              <div className="notice notice-warning">
                <p>
                  This step type does not accept a connection binding, but the
                  step sets {step.serviceKind ? 'serviceKind' : 'operation'}.
                </p>
                <div>
                  <button
                    type="button"
                    disabled={disabled}
                    onClick={() =>
                      updateStep({ serviceKind: null, operation: null })
                    }
                  >
                    Clear binding
                  </button>
                </div>
              </div>
            )}
        </div>
      )}

      {type && (
        <section className="builder-subsection" aria-label="Step configuration">
          <h5>Configuration</h5>
          {type.configuration.length === 0 && (
            <p className="muted small">This step type has no configuration.</p>
          )}
          <div className="builder-grid">
            {type.configuration.map((definition) => (
              <ConfigurationControl
                key={definition.name}
                definition={definition}
                value={step.configuration?.[definition.name] ?? ''}
                idPrefix={prefix}
                draft={draft}
                step={step}
                stepIndex={stepIndex}
                disabled={disabled}
                onChange={(value) => updateConfig(definition.name, value)}
              />
            ))}
          </div>
          {type.configuration.some(
            (definition) => definition.name === 'template',
          ) && (
            <p className="muted small">
              Templates insert values with double braces, for example{' '}
              <code>{'{{request}}'}</code> for a step input or{' '}
              <code>{'{{instruction}}'}</code> for a configuration value.
              {(type.templateNames ?? []).length > 0 && (
                <>
                  {' '}Step placeholders:{' '}
                  {(type.templateNames ?? []).map((name, index) => (
                    <span key={name}>
                      {index > 0 ? ', ' : ''}
                      <code>{`{{${name}}}`}</code>
                    </span>
                  ))}
                  .
                </>
              )}{' '}
              The runtime skips per-step timeouts; use host runtime limits instead.
            </p>
          )}
          {unknownConfigKeys.length > 0 && (
            <div className="notice notice-warning">
              <p>
                This step has configuration keys that the step type does not
                declare:
              </p>
              <ul className="builder-diagnostics">
                {unknownConfigKeys.map((key) => (
                  <li key={key}>
                    <code>{key}</code> = {step.configuration[key]}{' '}
                    <button
                      type="button"
                      className="link-button"
                      disabled={disabled}
                      onClick={() => updateConfig(key, '')}
                    >
                      Remove
                    </button>
                  </li>
                ))}
              </ul>
            </div>
          )}
        </section>
      )}

      {type && (
        <section className="builder-subsection" aria-label="Step inputs">
          <h5>Inputs</h5>
          {inputs.length === 0 && step.inputs.length === 0 && (
            <p className="muted small">This step type has no inputs.</p>
          )}
          {step.inputs.map((input, inputIndex) => {
            const port = portFor(inputs, input.name);
            const portKind = port?.kind ?? null;
            const modelPaths = modelOptionsForKind(portKind);
            const connection = connectionOptions(
              draft,
              step.id,
              portKind ?? 'text',
            );
            const validStepOutputs = connection.stepOutputs.filter(
              (option) => {
                const sourceStepId = option.value.split('.')[0];
                return (
                  sourceStepId === step.id ||
                  !wouldCreateDependencyCycle(
                    draft.steps,
                    step.id,
                    sourceStepId,
                  )
                );
              },
            );
            const currentFrom = input.from ?? '';
            const fromExists =
              !currentFrom ||
              connection.inputs.some((option) => option.value === currentFrom) ||
              validStepOutputs.some((option) => option.value === currentFrom);
            const currentModel = input.model ?? '';
            const modelExists =
              !currentModel || modelPaths.includes(currentModel);
            const inputId = `${prefix}-input-${inputIndex}`;
            const requiredPort = Boolean(port?.required);
            return (
              <div className="builder-connection" key={inputIndex}>
                <div className="builder-grid">
                  <label className="field" htmlFor={`${inputId}-port`}>
                    <span>
                      Input port {requiredPort && <span className="badge">required</span>}
                    </span>
                    <select
                      id={`${inputId}-port`}
                      disabled={disabled}
                      value={input.name}
                      onChange={(event) =>
                        changeInputPort(inputIndex, event.target.value)
                      }
                    >
                      {inputs
                        .filter(
                          (candidate) =>
                            candidate.name === input.name ||
                            !step.inputs.some(
                              (other) => other.name === candidate.name,
                            ),
                        )
                        .map((candidate) => (
                          <option key={candidate.name} value={candidate.name}>
                            {candidate.name} ({candidate.kind})
                            {candidate.required ? ' — required' : ''}
                          </option>
                        ))}
                      {!port && (
                        <option value={input.name}>
                          {input.name} (not in contract)
                        </option>
                      )}
                    </select>
                    {port && (
                      <span className="muted small">{port.description}</span>
                    )}
                  </label>
                  <label className="field" htmlFor={`${inputId}-source`}>
                    <span>Connect from</span>
                    <select
                      id={`${inputId}-source`}
                      disabled={disabled}
                      value={currentFrom}
                      onChange={(event) =>
                        changeInputSource(inputIndex, event.target.value)
                      }
                    >
                      <option value="">None — use the model below</option>
                      {connection.inputs.length > 0 && (
                        <optgroup label="Workflow inputs">
                          {connection.inputs.map((option) => (
                            <option key={option.value} value={option.value}>
                              {option.label} ({option.kind})
                            </option>
                          ))}
                        </optgroup>
                      )}
                      {validStepOutputs.length > 0 && (
                        <optgroup label="Step outputs">
                          {validStepOutputs.map((option) => (
                            <option key={option.value} value={option.value}>
                              {option.label} ({option.kind})
                            </option>
                          ))}
                        </optgroup>
                      )}
                      {!fromExists && (
                        <option value={currentFrom}>
                          {currentFrom} (unavailable)
                        </option>
                      )}
                    </select>
                    <span className="muted small">
                      Only compatible outputs are listed. Selecting a step output
                      also adds a dependency.
                    </span>
                  </label>
                  <label className="field" htmlFor={`${inputId}-model`}>
                    <span>Model</span>
                    <select
                      id={`${inputId}-model`}
                      disabled={disabled || Boolean(currentFrom)}
                      value={currentModel}
                      onChange={(event) =>
                        updateInput(inputIndex, {
                          model: event.target.value || null,
                        })
                      }
                    >
                      <option value="">Select a model</option>
                      {modelPaths.map((path) => {
                        const model = draft.models.find(
                          (item) => item.path === path,
                        );
                        return (
                          <option key={path} value={path}>
                            {model?.id || path} — {model?.kind ?? 'model'}
                          </option>
                        );
                      })}
                      {!modelExists && (
                        <option value={currentModel}>
                          {currentModel} (wrong kind or missing)
                        </option>
                      )}
                    </select>
                    <span className="muted small">
                      {currentFrom
                        ? 'The connected source sets the model.'
                        : portKind
                          ? `Models of kind ${portKind} are listed.`
                          : 'Package model file used by this port.'}
                    </span>
                  </label>
                </div>
                {!requiredPort && (
                  <div className="actions">
                    <button
                      type="button"
                      className="danger"
                      disabled={disabled}
                      onClick={() =>
                        updateStep({
                          inputs: step.inputs.filter(
                            (_, index) => index !== inputIndex,
                          ),
                        })
                      }
                    >
                      Remove input {input.name}
                    </button>
                  </div>
                )}
              </div>
            );
          })}
          {missingRequiredInputs.length > 0 && (
            <div className="notice notice-warning">
              <p>
                Required input ports are missing:
                {missingRequiredInputs.map((port) => port.name).join(', ')}.
              </p>
              <div className="actions">
                {missingRequiredInputs.map((port) => (
                  <button
                    key={port.name}
                    type="button"
                    disabled={disabled}
                    onClick={() => addInputPort(port)}
                  >
                    Add required input {port.name}
                  </button>
                ))}
              </div>
            </div>
          )}
          {missingOptionalInputs.length > 0 && (
            <div className="actions">
              {missingOptionalInputs.map((port) => (
                <button
                  key={port.name}
                  type="button"
                  disabled={disabled}
                  onClick={() => addInputPort(port)}
                >
                  Add optional input {port.name}
                </button>
              ))}
            </div>
          )}
        </section>
      )}

      {type && (
        <section className="builder-subsection" aria-label="Step outputs">
          <h5>Outputs</h5>
          {outputs.length === 0 && step.outputs.length === 0 && (
            <p className="muted small">This step type has no outputs.</p>
          )}
          {step.outputs.map((output, outputIndex) => {
            const port = portFor(outputs, output.name);
            const portKind = port?.kind ?? null;
            const modelPaths = modelOptionsForKind(portKind);
            const currentModel = output.model;
            const modelExists =
              !currentModel || modelPaths.includes(currentModel);
            const outputId = `${prefix}-output-${outputIndex}`;
            const requiredPort = Boolean(port?.required);
            return (
              <div className="builder-connection" key={outputIndex}>
                <div className="builder-grid">
                  <label className="field" htmlFor={`${outputId}-port`}>
                    <span>
                      Output port{' '}
                      {requiredPort && <span className="badge">required</span>}
                    </span>
                    <select
                      id={`${outputId}-port`}
                      disabled={disabled}
                      value={output.name}
                      onChange={(event) =>
                        changeOutputPort(outputIndex, event.target.value)
                      }
                    >
                      {outputs
                        .filter(
                          (candidate) =>
                            candidate.name === output.name ||
                            !step.outputs.some(
                              (other) => other.name === candidate.name,
                            ),
                        )
                        .map((candidate) => (
                          <option key={candidate.name} value={candidate.name}>
                            {candidate.name} ({candidate.kind})
                            {candidate.required ? ' — required' : ''}
                          </option>
                        ))}
                      {!port && (
                        <option value={output.name}>
                          {output.name} (not in contract)
                        </option>
                      )}
                    </select>
                    {port && (
                      <span className="muted small">{port.description}</span>
                    )}
                  </label>
                  <label className="field" htmlFor={`${outputId}-model`}>
                    <span>Output model</span>
                    <select
                      id={`${outputId}-model`}
                      disabled={disabled}
                      value={currentModel}
                      onChange={(event) =>
                        updateStep({
                          outputs: step.outputs.map((item, index) =>
                            index === outputIndex
                              ? { ...item, model: event.target.value }
                              : item,
                          ),
                        })
                      }
                    >
                      <option value="">Select a model</option>
                      {modelPaths.map((path) => {
                        const model = draft.models.find(
                          (item) => item.path === path,
                        );
                        return (
                          <option key={path} value={path}>
                            {model?.id || path} — {model?.kind ?? 'model'}
                          </option>
                        );
                      })}
                      {!modelExists && currentModel && (
                        <option value={currentModel}>
                          {currentModel} (wrong kind or missing)
                        </option>
                      )}
                    </select>
                    <span className="muted small">
                      {portKind
                        ? `Models of kind ${portKind} are listed.`
                        : 'Package model file that describes this output.'}
                    </span>
                  </label>
                </div>
                {!requiredPort && (
                  <div className="actions">
                    <button
                      type="button"
                      className="danger"
                      disabled={disabled}
                      onClick={() =>
                        updateStep({
                          outputs: step.outputs.filter(
                            (_, index) => index !== outputIndex,
                          ),
                        })
                      }
                    >
                      Remove output {output.name}
                    </button>
                  </div>
                )}
              </div>
            );
          })}
          {missingRequiredOutputs.length > 0 && (
            <div className="notice notice-warning">
              <p>
                Required output ports are missing:
                {missingRequiredOutputs.map((port) => port.name).join(', ')}.
              </p>
              <div className="actions">
                {missingRequiredOutputs.map((port) => (
                  <button
                    key={port.name}
                    type="button"
                    disabled={disabled}
                    onClick={() => addOutputPort(port)}
                  >
                    Add required output {port.name}
                  </button>
                ))}
              </div>
            </div>
          )}
          {missingOptionalOutputs.length > 0 && (
            <div className="actions">
              {missingOptionalOutputs.map((port) => (
                <button
                  key={port.name}
                  type="button"
                  disabled={disabled}
                  onClick={() => addOutputPort(port)}
                >
                  Add optional output {port.name}
                </button>
              ))}
            </div>
          )}
        </section>
      )}

      <section className="builder-subsection" aria-label="Step dependencies">
        <h5>Dependencies and condition</h5>
        {draft.steps.length <= 1 ? (
          <p className="muted small">
            Add another step to set dependencies between steps.
          </p>
        ) : (
          <div className="builder-dependencies">
            {draft.steps
              .filter((candidate) => candidate.id !== step.id)
              .map((candidate) => {
                const required = implied.includes(candidate.id);
                const cycle =
                  !required &&
                  wouldCreateDependencyCycle(
                    draft.steps,
                    step.id,
                    candidate.id,
                  );
                const checked =
                  step.dependsOn.includes(candidate.id) || required;
                const labelId = `${prefix}-dep-${candidate.id}`;
                return (
                  <label
                    key={candidate.id}
                    className="checkbox-field builder-dependency"
                    htmlFor={labelId}
                  >
                    <input
                      id={labelId}
                      type="checkbox"
                      disabled={disabled || required || cycle}
                      checked={checked}
                      onChange={(event) => {
                        updateStep({
                          dependsOn: event.target.checked
                            ? [...new Set([...step.dependsOn, candidate.id])]
                            : step.dependsOn.filter(
                                (dependency) => dependency !== candidate.id,
                              ),
                        });
                      }}
                    />
                    <span>
                      Runs after {candidate.id}
                      {required && (
                        <span className="muted small">
                          {' '}
                          — required by an input connection or condition
                        </span>
                      )}
                      {cycle && (
                        <span className="muted small">
                          {' '}
                          — disabled because it would create a cycle
                        </span>
                      )}
                    </span>
                  </label>
                );
              })}
          </div>
        )}
        {missingDependencies.length > 0 && (
          <div className="notice notice-warning">
            <p>
              Unknown dependencies: {missingDependencies.join(', ')}.
            </p>
            <div className="actions">
              {missingDependencies.map((dependency) => (
                <button
                  key={dependency}
                  type="button"
                  disabled={disabled}
                  onClick={() =>
                    updateStep({
                      dependsOn: step.dependsOn.filter(
                        (item) => item !== dependency,
                      ),
                    })
                  }
                >
                  Remove dependency {dependency}
                </button>
              ))}
            </div>
          </div>
        )}
        <div className="builder-condition">
          <div className="builder-grid">
            <label className="field" htmlFor={`${prefix}-condition-path`}>
              <span>Condition output path (optional)</span>
              <input
                id={`${prefix}-condition-path`}
                list={`${prefix}-condition-paths`}
                disabled={disabled}
                placeholder="review.result.score"
                value={conditionPath}
                onChange={(event) =>
                  setCondition(
                    event.target.value,
                    conditionOperator,
                    conditionValue,
                  )
                }
              />
              <datalist id={`${prefix}-condition-paths`}>
                {conditionPaths.map((path) => (
                  <option key={path} value={path} />
                ))}
              </datalist>
              <span className="muted small">
                Path to an output of an earlier step, for example
                review.result.score.
              </span>
            </label>
            <label className="field" htmlFor={`${prefix}-condition-operator`}>
              <span>Operator</span>
              <select
                id={`${prefix}-condition-operator`}
                disabled={disabled}
                value={conditionOperator}
                onChange={(event) =>
                  setCondition(
                    conditionPath,
                    event.target.value,
                    conditionValue,
                  )
                }
              >
                {['>=', '>', '<=', '<', '==', '!=', 'contains'].map(
                  (operator) => (
                    <option key={operator} value={operator}>
                      {operator}
                    </option>
                  ),
                )}
              </select>
            </label>
            <label className="field" htmlFor={`${prefix}-condition-value`}>
              <span>Condition value</span>
              <input
                id={`${prefix}-condition-value`}
                disabled={disabled}
                placeholder="4 or &quot;ready&quot; or true"
                value={conditionValue}
                onChange={(event) =>
                  setCondition(
                    conditionPath,
                    conditionOperator,
                    event.target.value,
                  )
                }
              />
              <span className="muted small">
                Numbers, true/false and null are typed. Other text is text; use
                quotes for text with spaces.
              </span>
            </label>
          </div>
          {conditionPath && conditionValue && (
            <p className="muted small">
              Current condition: <code>{step.when}</code>. The step is skipped
              when the condition is false.
            </p>
          )}
          {conditionPath && !conditionValue && (
            <p className="notice notice-warning">
              <span>
                A condition needs an output path, an operator and a value. The
                incomplete condition is not saved.
              </span>
            </p>
          )}
          {(conditionPath || conditionOperator !== '>=' || conditionValue) && (
            <div className="actions">
              <button
                type="button"
                disabled={disabled}
                onClick={() => setCondition('', '>=', '')}
              >
                Clear condition
              </button>
            </div>
          )}
          {waitFor.length > 0 && (
            <p className="muted small">
              Waits for: {waitFor.join(', ')}.
            </p>
          )}
        </div>
      </section>

      <details className="builder-advanced">
        <summary>Advanced step metadata</summary>
        <KeyValueEditor
          label={`Step ${step.id || stepIndex + 1} metadata`}
          entries={step.metadata ?? {}}
          disabled={disabled}
          addLabel="Add step metadata entry"
          onChange={(entries) => updateStep({ metadata: entries })}
        />
      </details>
    </article>
  );
}

interface ConfigurationControlProps {
  definition: WorkflowConfiguration;
  value: string;
  idPrefix: string;
  draft: BuilderDraft;
  step: WorkflowStep;
  stepIndex: number;
  disabled: boolean;
  onChange: (value: string) => void;
}

function ConfigurationControl({
  definition,
  value,
  idPrefix,
  draft,
  step,
  stepIndex,
  disabled,
  onChange,
}: ConfigurationControlProps) {
  const id = `${idPrefix}-config-${definition.name}`;
  const help = (
    <>
      {definition.description}
      {definition.default !== null && definition.default !== undefined && (
        <span className="muted small">
          {' '}
          Default: <code>{definition.default}</code>.
        </span>
      )}
      {definition.minimum !== null && definition.minimum !== undefined && (
        <span className="muted small"> Minimum: {definition.minimum}.</span>
      )}
      {definition.maximum !== null && definition.maximum !== undefined && (
        <span className="muted small"> Maximum: {definition.maximum}.</span>
      )}
    </>
  );

  if (definition.type === 'boolean') {
    return (
      <label className="field" htmlFor={id}>
        <span>
          {definition.name}
          {definition.required && <strong className="required"> required</strong>}
        </span>
        <select
          id={id}
          disabled={disabled}
          value={value}
          onChange={(event) => onChange(event.target.value)}
        >
          <option value="">
            {definition.default
              ? `Use default (${definition.default})`
              : definition.required
                ? 'Choose a value'
                : 'Not set'}
          </option>
          <option value="true">true</option>
          <option value="false">false</option>
        </select>
        <span className="muted small">{help}</span>
      </label>
    );
  }

  if (definition.type === 'integer' || definition.type === 'number') {
    return (
      <label className="field" htmlFor={id}>
        <span>
          {definition.name}
          {definition.required && <strong className="required"> required</strong>}
        </span>
        <input
          id={id}
          type="number"
          step={definition.type === 'integer' ? '1' : 'any'}
          min={definition.minimum ?? undefined}
          max={definition.maximum ?? undefined}
          disabled={disabled}
          placeholder={definition.default ?? undefined}
          value={value}
          onChange={(event) => onChange(event.target.value)}
        />
        <span className="muted small">{help}</span>
      </label>
    );
  }

  if (definition.name === 'format') {
    return (
      <label className="field" htmlFor={id}>
        <span>
          {definition.name}
          {definition.required && <strong className="required"> required</strong>}
        </span>
        <select
          id={id}
          disabled={disabled}
          value={value}
          onChange={(event) => onChange(event.target.value)}
        >
          <option value="">
            {definition.default
              ? `Use default (${definition.default})`
              : definition.required
                ? 'Choose a value'
                : 'Not set'}
          </option>
          <option value="text">text</option>
          <option value="json">json</option>
        </select>
        <span className="muted small">{help}</span>
      </label>
    );
  }

  if (definition.name === 'retryStep' || definition.name === 'reviseStep') {
    const stepOptions = draft.steps.filter(
      (candidate, index) =>
        candidate.id !== step.id && index !== stepIndex,
    );
    return (
      <label className="field" htmlFor={id}>
        <span>
          {definition.name}
          {definition.required && <strong className="required"> required</strong>}
        </span>
        <select
          id={id}
          disabled={disabled}
          value={value}
          onChange={(event) => onChange(event.target.value)}
        >
          <option value="">Not set</option>
          {stepOptions.map((candidate) => (
            <option key={candidate.id} value={candidate.id}>
              {candidate.id} — {candidate.description || candidate.type}
            </option>
          ))}
          {value && !stepOptions.some((candidate) => candidate.id === value) && (
            <option value={value}>{value} (unavailable)</option>
          )}
        </select>
        <span className="muted small">{help}</span>
      </label>
    );
  }

  if (definition.name === 'model') {
    return (
      <label className="field" htmlFor={id}>
        <span>
          {definition.name}
          {definition.required && <strong className="required"> required</strong>}
        </span>
        <select
          id={id}
          disabled={disabled}
          value={value}
          onChange={(event) => onChange(event.target.value)}
        >
          <option value="">Choose a model</option>
          {draft.models.map((model) => (
            <option key={model.path} value={model.path}>
              {model.id} — {model.kind} ({model.path})
            </option>
          ))}
          {value &&
            !draft.models.some((model) => model.path === value) && (
              <option value={value}>{value} (unavailable)</option>
            )}
        </select>
        <span className="muted small">
          {help} Include this model in the workflow package; the configuration
          references its file path.
        </span>
      </label>
    );
  }

  const longText =
    definition.name === 'template' ||
    definition.name === 'instruction' ||
    definition.name === 'rubric' ||
    definition.name === 'conditions' ||
    value.includes('\n') ||
    value.length > 80;

  if (definition.type === 'string' && longText) {
    return (
      <label className="field builder-config-wide" htmlFor={id}>
        <span>
          {definition.name}
          {definition.required && <strong className="required"> required</strong>}
        </span>
        <textarea
          id={id}
          rows={definition.name === 'template' ? 5 : 3}
          spellCheck={definition.name !== 'template'}
          disabled={disabled}
          placeholder={definition.default ?? undefined}
          value={value}
          onChange={(event) => onChange(event.target.value)}
        />
        <span className="muted small">{help}</span>
      </label>
    );
  }

  if (definition.type === 'array' || definition.type === 'object') {
    return (
      <label className="field builder-config-wide" htmlFor={id}>
        <span>
          {definition.name}
          {definition.required && <strong className="required"> required</strong>}
        </span>
        <textarea
          id={id}
          rows={4}
          spellCheck={false}
          disabled={disabled}
          placeholder="JSON value"
          value={value}
          onChange={(event) => onChange(event.target.value)}
        />
        <span className="muted small">{help}</span>
      </label>
    );
  }

  return (
    <label className="field" htmlFor={id}>
      <span>
        {definition.name}
        {definition.required && <strong className="required"> required</strong>}
      </span>
      <input
        id={id}
        disabled={disabled}
        placeholder={definition.default ?? undefined}
        value={value}
        onChange={(event) => onChange(event.target.value)}
      />
      <span className="muted small">{help}</span>
    </label>
  );
}
