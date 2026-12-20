import type { BuilderDraft } from '../../api/workflowBuilderApi';
import type {
  WorkflowStep,
  WorkflowStepType,
} from '../../lib/workflowBuilder';
import { ConfigurationControl } from './ConfigurationControl';

interface StepConfigurationSectionProps {
  draft: BuilderDraft;
  step: WorkflowStep;
  stepIndex: number;
  type: WorkflowStepType;
  prefix: string;
  disabled: boolean;
  onUpdateConfig: (name: string, value: string) => void;
}

export function StepConfigurationSection({
  draft,
  step,
  stepIndex,
  type,
  prefix,
  disabled,
  onUpdateConfig,
}: StepConfigurationSectionProps) {
  const unknownConfigKeys = Object.keys(step.configuration ?? {}).filter(
    (key) => !type.configuration.some((definition) => definition.name === key),
  );

  return (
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
            onChange={(value) => onUpdateConfig(definition.name, value)}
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
                  onClick={() => onUpdateConfig(key, '')}
                >
                  Remove
                </button>
              </li>
            ))}
          </ul>
        </div>
      )}
    </section>
  );
}
