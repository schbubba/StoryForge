import type { BuilderDraft } from '../../api/workflowBuilderApi';
import {
  impliedDependencies,
  wouldCreateDependencyCycle,
  type WorkflowStep,
} from '../../lib/workflowBuilder';
import { StepConditionEditor } from './StepConditionEditor';

interface StepDependenciesSectionProps {
  draft: BuilderDraft;
  step: WorkflowStep;
  prefix: string;
  disabled: boolean;
  conditionPath: string;
  conditionOperator: string;
  conditionValue: string;
  conditionPaths: readonly string[];
  onChangeCondition: (path: string, operator: string, value: string) => void;
  onChangeDependsOn: (dependsOn: string[]) => void;
}

export function StepDependenciesSection({
  draft,
  step,
  prefix,
  disabled,
  conditionPath,
  conditionOperator,
  conditionValue,
  conditionPaths,
  onChangeCondition,
  onChangeDependsOn,
}: StepDependenciesSectionProps) {
  const implied = impliedDependencies(step);
  const missingDependencies = step.dependsOn.filter(
    (dependency) => !draft.steps.some((item) => item.id === dependency),
  );

  return (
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
                    onChange={(event) =>
                      onChangeDependsOn(
                        event.target.checked
                          ? [...new Set([...step.dependsOn, candidate.id])]
                          : step.dependsOn.filter(
                              (dependency) => dependency !== candidate.id,
                            ),
                      )
                    }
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
                  onChangeDependsOn(
                    step.dependsOn.filter((item) => item !== dependency),
                  )
                }
              >
                Remove dependency {dependency}
              </button>
            ))}
          </div>
        </div>
      )}
      <StepConditionEditor
        step={step}
        prefix={prefix}
        disabled={disabled}
        conditionPath={conditionPath}
        conditionOperator={conditionOperator}
        conditionValue={conditionValue}
        conditionPaths={conditionPaths}
        onChangeCondition={onChangeCondition}
      />
    </section>
  );
}
