import type { WorkflowStep } from '../../lib/workflowBuilder';

interface StepConditionEditorProps {
  step: WorkflowStep;
  prefix: string;
  disabled: boolean;
  conditionPath: string;
  conditionOperator: string;
  conditionValue: string;
  conditionPaths: readonly string[];
  onChangeCondition: (path: string, operator: string, value: string) => void;
}

export function StepConditionEditor({
  step,
  prefix,
  disabled,
  conditionPath,
  conditionOperator,
  conditionValue,
  conditionPaths,
  onChangeCondition,
}: StepConditionEditorProps) {
  const waitFor = step.dependsOn;

  return (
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
              onChangeCondition(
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
              onChangeCondition(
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
              onChangeCondition(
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
            onClick={() => onChangeCondition('', '>=', '')}
          >
            Clear condition
          </button>
        </div>
      )}
      {waitFor.length > 0 && (
        <p className="muted small">Waits for: {waitFor.join(', ')}.</p>
      )}
    </div>
  );
}
